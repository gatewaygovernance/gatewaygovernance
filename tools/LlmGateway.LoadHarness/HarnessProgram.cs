using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Gateway.TestSupport;
using LlmGateway.Host;
using LlmGateway.Pipeline;
using LlmGateway.Providers;
using Platform.Audit;
using Platform.Identity;

namespace LlmGateway.LoadHarness;

/// <summary>
/// Hosts the full LLM gateway pipeline (workload-token validation, policy, enforcement, validation, routing, rate
/// limits, budgets, prompt and completion inspection, audit) against a stub issuer, a policy file and an instant model
/// provider, and exposes <c>/harness/tokens</c> so k6 can authenticate (LG-N01). Budgets are in memory, so the
/// environment is <c>staging</c>; the budget store's own latency is a dependency, measured apart.
/// <c>/harness/stages</c> gives mean milliseconds per stage, and <c>/harness/requests</c> server-side percentiles of
/// whole requests, so client and network noise can be told apart from gateway time.
/// Environment: <c>HARNESS_COMPLETION</c> sets the model's answer text; any setting can be overridden with an
/// environment variable (e.g. <c>Telemetry__SampleRatio=1</c>).
/// </summary>
public static class HarnessProgram
{
    /// <summary>Principal of the load-test agent.</summary>
    public const string AgentPrincipal = "spn-llm-load";

    private const string Endpoint = "https://models.harness/v1";

    /// <summary>
    /// Starts the harness.
    /// </summary>
    /// <param name="args">Command-line arguments (e.g. <c>--urls</c>).</param>
    /// <returns>A task that completes on shutdown.</returns>
    public static async Task Main(string[] args)
    {
        var agentIssuer = new TestIssuer(TestDefaults.AgentIssuer, TestDefaults.AgentClaims);
        var adminIssuer = new TestIssuer("https://llm-admins.harness");
        var metadata = new StubHttpHandler();
        agentIssuer.Publish(metadata);
        adminIssuer.Publish(metadata);

        var directory = Directory.CreateTempSubdirectory("llm-harness").FullName;
        await File.WriteAllTextAsync(Path.Combine(directory, "model-key"), "harness-provider-key");
        var policyFile = Path.Combine(directory, "policy.yaml");
        await File.WriteAllTextAsync(policyFile, $"""
            agents:
              - externalKey: agent-llm-load
                principalId: {AgentPrincipal}
                environment: staging
                riskTier: 2
                agentCallsPerMinute: 100000000
                models:
                  - key: chat-large
                    modelId: vendor-chat-large
                    versions: ["2026-09-01"]
                    dataClasses: [claims]
            """);

        // rate-limits stays on, with ceilings above the load so the run measures overhead rather than refusals.
        var controlsFile = Path.Combine(directory, "llm-gateway.yaml");
        await File.WriteAllTextAsync(controlsFile, "component: llm-gateway\ncontrols:\n  rate-limits:\n    settings: { requestsPerMinute: 100000000, tokensPerMinute: 100000000000 }\n"
            + (Environment.GetEnvironmentVariable("HARNESS_CONTROLS") ?? string.Empty));

        // A test host: the audit sinks are in memory, which a production host refuses (ADR-0006).
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, EnvironmentName = AuditServiceCollectionExtensions.TestingEnvironment });
        builder.Configuration.AddInMemoryCollection(Settings(directory, policyFile, adminIssuer.Issuer, agentIssuer.Issuer));
        builder.Configuration["Controls:File"] = controlsFile;
        builder.Configuration.AddEnvironmentVariables();
        builder.AddLlmGateway();
        builder.Services.AddHttpClient(PlatformIdentityServiceCollectionExtensions.MetadataClientName).ConfigurePrimaryHttpMessageHandler(() => metadata);
        builder.Services.AddHttpClient(ProviderHttp.ClientName).ConfigurePrimaryHttpMessageHandler(() => new InstantModelHandler(Environment.GetEnvironmentVariable("HARNESS_COMPLETION") ?? "Claim C1 is paid."));

        var timings = new ConcurrentDictionary<string, (long Ticks, long Calls)>();
        var requests = new ConcurrentQueue<double>();
        foreach (var descriptor in builder.Services.Where(d => d.ServiceType == typeof(ILlmStage)).ToList())
        {
            builder.Services.Remove(descriptor);
            builder.Services.AddSingleton<ILlmStage>(provider => new TimedStage(
                (ILlmStage)(descriptor.ImplementationInstance ?? descriptor.ImplementationFactory?.Invoke(provider) ?? ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType!)),
                timings));
        }

        var app = builder.Build();
        app.Use(async (http, next) =>
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            await next(http);
            if (http.Request.Path.StartsWithSegments("/v1"))
            {
                var elapsed = System.Diagnostics.Stopwatch.GetTimestamp() - started;
                timings.AddOrUpdate("(whole request)", (elapsed, 1), (_, t) => (t.Ticks + elapsed, t.Calls + 1));
                requests.Enqueue(elapsed * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            }
        });
        app.UseLlmGateway();
        app.MapGet("/harness/stages", () => TimedStage.Means(timings));
        app.MapGet("/harness/requests", () =>
        {
            var sorted = requests.Order().ToList();
            double At(double q) => sorted.Count == 0 ? 0 : Math.Round(sorted[(int)Math.Min(sorted.Count - 1, Math.Floor(q * sorted.Count))], 3);
            return new { count = sorted.Count, p50 = At(0.50), p95 = At(0.95), p99 = At(0.99), max = sorted.Count == 0 ? 0 : Math.Round(sorted[^1], 3) };
        });
        app.MapGet("/harness/tokens", () => new { actor = agentIssuer.Token(AgentPrincipal, lifetime: TimeSpan.FromHours(2)) });
        await app.RunAsync();
    }

    /// <summary>
    /// The gateway settings: staging, file policy, library guardrail, memory budgets and state, in-memory audit.
    /// </summary>
    private static Dictionary<string, string?> Settings(string directory, string policyFile, string adminAuthority, string agentIssuer) => new()
    {
        ["Logging:LogLevel:Default"] = "Information",
        ["Logging:LogLevel:Microsoft.AspNetCore"] = "Warning",
        ["Logging:LogLevel:System.Net.Http.HttpClient"] = "Warning",
        ["LlmGateway:Environment"] = "staging",
        ["Integrations:Policy"] = "file",
        ["Integrations:PolicyFile"] = policyFile,
        ["Integrations:Credentials"] = "file",
        ["Integrations:CredentialsFile"] = WriteEmptyKeys(directory),
        ["Integrations:Guardrail"] = "library",
        ["Integrations:Budgets"] = "memory",
        ["Messaging:Provider"] = "InMemory",
        ["State:Store"] = "InMemory",
        ["State:AllowInMemory"] = "true",
        ["Audit:Transport"] = "InMemory",
        ["Siem:Transport"] = "InMemory",
        ["Admin:Port"] = "8081",
        ["Admin:Authority"] = adminAuthority,
        ["Admin:Audience"] = "llm-gateway-admin",
        ["Telemetry:SubjectHmacKey"] = "harness-subject-hmac-key-0123456789abcdef",
        ["Telemetry:RedactLogs"] = "true",
        ["ProviderSecrets:Directory"] = directory,
        ["IdentityProviders:0:Id"] = "agents",
        ["IdentityProviders:0:Type"] = "oidc",
        ["IdentityProviders:0:Issuer"] = agentIssuer,
        ["IdentityProviders:0:Audiences:0"] = TestDefaults.Audience,
        ["IdentityProviders:0:Roles:0"] = "Actor",
        ["IdentityProviders:0:RequiredScopes:0"] = TestDefaults.AgentScope,
        ["IdentityProviders:0:RequireHttpsMetadata"] = "false",
        ["Bindings:0:Model"] = "chat-large",
        ["Bindings:0:Version"] = "2026-09-01",
        ["Bindings:0:Adapter"] = "openai-compatible",
        ["Bindings:0:Endpoint"] = Endpoint,
        ["Bindings:0:UpstreamModel"] = "vendor-chat-large",
        ["Bindings:0:Credential:SecretRef"] = "model-key",
        ["Bindings:0:Limits:MaxOutputTokens"] = "4096",
        ["Bindings:0:Limits:DefaultMaxOutputTokens"] = "256",
        ["Bindings:0:Pricing:Currency"] = "USD",
        ["Bindings:0:Pricing:InputPer1M"] = "2.50",
        ["Bindings:0:Pricing:OutputPer1M"] = "10.00",
    };

    /// <summary>
    /// Writes an empty key file: the harness authenticates with workload tokens only.
    /// </summary>
    private static string WriteEmptyKeys(string directory)
    {
        var path = Path.Combine(directory, "keys.yaml");
        File.WriteAllText(path, "keys: []\n");
        return path;
    }

    /// <summary>
    /// Answers every chat completion at once with a fixed OpenAI-shaped completion.
    /// </summary>
    /// <param name="text">Answer text.</param>
    private sealed class InstantModelHandler(string text) : HttpMessageHandler
    {
        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = $$$"""
                {"id":"cmpl-harness","object":"chat.completion","created":1767225600,"model":"vendor-chat-large",
                 "choices":[{"index":0,"message":{"role":"assistant","content":{{{System.Text.Json.JsonSerializer.Serialize(text)}}}},"finish_reason":"stop"}],
                 "usage":{"prompt_tokens":24,"completion_tokens":8,"total_tokens":32}}
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
