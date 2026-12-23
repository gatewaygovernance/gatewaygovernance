using Azure.Core;
using Gateway.TestSupport;
using LlmGateway.Pipeline.Inspection;
using LlmGateway.Pipeline.Stages;
using LlmGateway.Providers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Alerts;
using Platform.Audit.Transports;
using Platform.Controls.Model;
using Platform.Identity;
using Platform.Policy.Client;

namespace LlmGateway.IntegrationTests.Infrastructure;

/// <summary>
/// Hosts the real LLM gateway with stub issuers, a stub registry (policies, allowlists, key introspection) and stub
/// model providers. Everything security-relevant (key introspection, token validation, policy, routing, audit) runs
/// unmodified.
/// </summary>
/// <param name="overrides">Extra configuration.</param>
/// <param name="controls">Body of a controls file (after the <c>component</c> line), or <c>null</c> for none.</param>
/// <param name="configureServices">Extra service registrations, applied last.</param>
public sealed class LlmGatewayFactory(
    IReadOnlyDictionary<string, string?>? overrides = null,
    string? controls = null,
    Action<IServiceCollection>? configureServices = null) : WebApplicationFactory<Program>
{
    /// <summary>Token the gateway's stand-in workload credential issues for the guardrail service.</summary>
    public const string GuardrailToken = "guardrail-workload-token";
    /// <summary>Catalog key of the chat model the tests route to.</summary>
    public const string ChatModel = "chat-large";

    /// <summary>Its version.</summary>
    public const string ChatVersion = "2026-09-01";

    /// <summary>Catalog key of the embeddings model.</summary>
    public const string EmbedModel = "embed-small";

    /// <summary>Primary binding endpoint.</summary>
    public const string PrimaryEndpoint = "https://models-a.test/v1";

    /// <summary>Failover binding endpoint.</summary>
    public const string SecondaryEndpoint = "https://models-b.test/v1";

    /// <summary>Provider key the gateway holds (never the agent's).</summary>
    public const string ProviderKey = "provider-secret-value";

    private readonly string _secrets = Directory.CreateTempSubdirectory("llm-gw-secrets").FullName;

    /// <summary>Schema holding this gateway's budget counters and ledger.</summary>
    public string BudgetSchema { get; } = BudgetDatabase.NewSchema();

    /// <summary>Issuer trusted for agent (workload) tokens.</summary>
    public TestIssuer AgentIssuer { get; } = new(TestDefaults.AgentIssuer, TestDefaults.AgentClaims);

    /// <summary>Issuer trusted for subject tokens.</summary>
    public TestIssuer HumanIssuer { get; } = new(TestDefaults.HumanIssuer);

    /// <summary>Issuer for administrators.</summary>
    public TestIssuer AdminIssuer { get; } = new("https://llm-admins.test");

    /// <summary>Admin plane port.</summary>
    public const int AdminPort = 8081;

    /// <summary>Data-plane (agent API) port.</summary>
    public const int DataPlanePort = 8080;

    /// <summary>Audience of admin tokens.</summary>
    public const string AdminAudience = "llm-gateway-admin";

    /// <summary>Stub serving issuer metadata.</summary>
    public StubHttpHandler IdpMetadata { get; } = new();

    /// <summary>Stub registry.</summary>
    public FakeRegistry Registry { get; } = new();

    /// <summary>Stub model providers.</summary>
    public FakeModelServer Models { get; } = new();

    /// <summary>Sponsor alerts raised.</summary>
    public RecordingAlerts Alerts { get; } = new();

    /// <summary>The gateway's stand-in workload credential for the guardrail service.</summary>
    public StaticTokenCredential GuardrailCredential { get; } = new(GuardrailToken);

    /// <summary>The audit sink's transport.</summary>
    public InMemoryEventTransport Audit => Services.GetRequiredKeyedService<InMemoryEventTransport>(LlmAuditSections.Audit);

    /// <summary>The SIEM sink's transport.</summary>
    public InMemoryEventTransport Siem => Services.GetRequiredKeyedService<InMemoryEventTransport>(LlmAuditSections.Siem);

    /// <summary>
    /// Configures the host for tests.
    /// </summary>
    /// <param name="builder">Web host builder.</param>
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        AgentIssuer.Publish(IdpMetadata);
        HumanIssuer.Publish(IdpMetadata);
        AdminIssuer.Publish(IdpMetadata);
        File.WriteAllText(Path.Combine(_secrets, "model-key"), ProviderKey);
        var controlsFile = Path.Combine(_secrets, "llm-gateway.yaml");
        if (controls is not null) File.WriteAllText(controlsFile, "component: llm-gateway\n" + controls);

        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration(config =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["LlmGateway:Environment"] = "prod",
                ["Integrations:Policy"] = "registry",
                ["Integrations:Credentials"] = "registry",
                ["Integrations:Guardrail"] = "library",
                ["Integrations:Budgets"] = "postgres",
                ["ConnectionStrings:Budgets"] = BudgetDatabase.ConnectionString(),
                ["Budgets:Schema"] = BudgetSchema,
                ["Messaging:Provider"] = "InMemory",
                ["Messaging:SubscriptionName"] = "llm-gateway-tests",
                ["Registry:BaseUrl"] = FakeRegistry.BaseUrl,
                ["Registry:AuthMode"] = "None",
                ["State:Store"] = "InMemory",
                ["State:AllowInMemory"] = "true",
                ["Audit:Transport"] = "InMemory",
                ["Audit:FlushInterval"] = "00:00:00.010",
                ["Siem:Transport"] = "InMemory",
                ["Siem:FlushInterval"] = "00:00:00.010",
                ["PolicyCache:LocalTtl"] = "00:00:00",
                ["PolicyCache:RevalidateAfter"] = "00:00:00",
                ["Admin:Port"] = AdminPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Admin:Authority"] = AdminIssuer.Issuer,
                ["Admin:Audience"] = AdminAudience,
                ["Telemetry:SubjectHmacKey"] = "test-subject-hmac-key-0123456789abcdef",
                ["ProviderSecrets:Directory"] = _secrets,
                ["IdentityProviders:0:Id"] = "agents",
                ["IdentityProviders:0:Type"] = "oidc",
                ["IdentityProviders:0:Issuer"] = AgentIssuer.Issuer,
                ["IdentityProviders:0:Audiences:0"] = TestDefaults.Audience,
                ["IdentityProviders:0:Roles:0"] = "Actor",
                ["IdentityProviders:0:RequiredScopes:0"] = TestDefaults.AgentScope,
                ["IdentityProviders:1:Id"] = "humans",
                ["IdentityProviders:1:Type"] = "oidc",
                ["IdentityProviders:1:Issuer"] = HumanIssuer.Issuer,
                ["IdentityProviders:1:Audiences:0"] = TestDefaults.Audience,
                ["IdentityProviders:1:Roles:0"] = "Subject",
                ["IdentityProviders:1:AllowUnscopedTokens"] = "true",
            };
            if (controls is not null) settings["Controls:File"] = controlsFile;
            AddBinding(settings, 0, ChatModel, ChatVersion, PrimaryEndpoint, "vendor-chat-large", "eu-west");
            AddBinding(settings, 1, ChatModel, ChatVersion, SecondaryEndpoint, "vendor-chat-large", "us-east");
            AddBinding(settings, 2, EmbedModel, "1", PrimaryEndpoint, "vendor-embed", null);
            foreach (var (key, value) in overrides ?? new Dictionary<string, string?>()) settings[key] = value;
            config.AddInMemoryCollection(settings);
        });

        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient(PlatformIdentityServiceCollectionExtensions.MetadataClientName).ConfigurePrimaryHttpMessageHandler(() => IdpMetadata);
            services.Configure<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>(LlmGateway.Host.LlmAdmin.Scheme, o => o.BackchannelHttpHandler = IdpMetadata);
            services.AddHttpClient(RegistryPolicyClient.ClientName).ConfigurePrimaryHttpMessageHandler(() => Registry.Handler);
            services.AddHttpClient(ProviderHttp.ClientName).ConfigurePrimaryHttpMessageHandler(() => Models.Handler);
            if (overrides?.GetValueOrDefault("Integrations:Policy") != "file")
            {
                services.RemoveAll<IPolicySource>();
                services.AddSingleton<IPolicySource>(Registry.Policies);
            }
            services.RemoveAll<IControlExceptionVerifier>();
            services.RemoveAll<ISponsorAlertPublisher>();
            services.AddSingleton<ISponsorAlertPublisher>(Alerts);
            services.AddKeyedSingleton<TokenCredential>(ServiceGuardrail.ClientName, GuardrailCredential);
            configureServices?.Invoke(services);
        });
    }

    /// <summary>
    /// Creates an HTTP client whose requests arrive on a listener port. The test server has no sockets, so the port is
    /// set on the connection as Kestrel reports it; the Host header (from <paramref name="authority"/>) is the client's
    /// own claim.
    /// </summary>
    /// <param name="localPort">Listener port the requests arrive on.</param>
    /// <param name="authority">Host and port the requests name, defaulting to the listener's.</param>
    /// <returns>The client.</returns>
    public HttpClient Listener(int localPort, string? authority = null) =>
        new(Server.CreateHandler(http => http.Connection.LocalPort = localPort)) { BaseAddress = new Uri($"http://{authority ?? $"localhost:{localPort}"}") };

    /// <summary>
    /// Removes the temporary secrets directory.
    /// </summary>
    /// <param name="disposing">Whether called from Dispose.</param>
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(_secrets)) Directory.Delete(_secrets, recursive: true);
    }

    /// <summary>
    /// Adds a provider binding to the settings.
    /// </summary>
    private static void AddBinding(Dictionary<string, string?> settings, int index, string model, string version, string endpoint, string upstream, string? region)
    {
        var prefix = $"Bindings:{index}:";
        settings[prefix + "Model"] = model;
        settings[prefix + "Version"] = version;
        settings[prefix + "Adapter"] = "openai-compatible";
        settings[prefix + "Endpoint"] = endpoint;
        settings[prefix + "UpstreamModel"] = upstream;
        settings[prefix + "Region"] = region;
        settings[prefix + "Credential:SecretRef"] = "model-key";
        settings[prefix + "Limits:MaxOutputTokens"] = "4096";
        settings[prefix + "Limits:DefaultMaxOutputTokens"] = "512";
        settings[prefix + "Pricing:Currency"] = "USD";
        settings[prefix + "Pricing:InputPer1M"] = "2.50";
        settings[prefix + "Pricing:OutputPer1M"] = "10.00";
    }
}

/// <summary>
/// A workload credential that issues a fixed token and records the scopes asked for.
/// </summary>
/// <param name="token">Token.</param>
public sealed class StaticTokenCredential(string token) : TokenCredential
{
    /// <summary>Scopes requested.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> Scopes { get; } = new();

    /// <inheritdoc />
    public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
    {
        foreach (var scope in requestContext.Scopes) Scopes.Enqueue(scope);
        return new AccessToken(token, DateTimeOffset.UtcNow.AddHours(1));
    }

    /// <inheritdoc />
    public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
        ValueTask.FromResult(GetToken(requestContext, cancellationToken));
}

/// <summary>
/// Records sponsor alerts instead of publishing them.
/// </summary>
public sealed class RecordingAlerts : ISponsorAlertPublisher
{
    /// <summary>Alerts raised.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<SponsorAlert> Raised { get; } = new();

    /// <inheritdoc />
    public Task PublishAsync(SponsorAlert alert, CancellationToken cancellationToken)
    {
        Raised.Enqueue(alert);
        return Task.CompletedTask;
    }
}
