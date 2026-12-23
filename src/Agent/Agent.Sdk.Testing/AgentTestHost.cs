using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Agent.Sdk.Gateways;
using Agent.Sdk.Handoff;
using Agent.Sdk.Identity;
using Agent.Sdk.Loop;
using Agent.Sdk.Prompts;
using Evaluation.Harness.Running;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Platform.Audit;
using Platform.Audit.Transports;
using Platform.Identity;
using Platform.Testing;

namespace Agent.Sdk.Testing;

/// <summary>
/// Runs an agent in-process exactly as deployed, with fakes for everything outside it: the LLM gateway, the MCP gateway,
/// the handoff channel, the prompt store, the person issuer and the agent's workload identity. State and audit are in
/// memory. The agent keeps its own routing, bounds and prompt name from its configuration.
/// </summary>
/// <typeparam name="TEntry">A type in the agent's entry assembly (usually <c>Program</c>).</typeparam>
public class AgentTestHost<TEntry> : WebApplicationFactory<TEntry>
    where TEntry : class
{
    /// <summary>The agent's audience under test (tokens are always bound to it).</summary>
    public const string Audience = "api://agent-under-test";

    /// <summary>The scope every person token carries for the agent's API (token-scopes).</summary>
    public const string ApiScope = "agent.chat";

    private readonly Lazy<FakeMcpGateway> _mcp = new(() => new FakeMcpGateway());

    /// <summary>Issuer of people's tokens.</summary>
    public TestIssuer People { get; } = new("https://people.issuer.test");

    /// <summary>The LLM gateway.</summary>
    public FakeLlmGateway Llm { get; } = new();

    /// <summary>The MCP gateway.</summary>
    public FakeMcpGateway Mcp => _mcp.Value;

    /// <summary>The handoff channel.</summary>
    public FakeHandoffChannel Channel { get; } = new();

    /// <summary>The registry, holding the agent's handoff routes from its contract.</summary>
    public FakeAgentRegistry Registry { get; } = new();

    /// <summary>The prompt store.</summary>
    public InMemoryPromptStore Prompts { get; } = new();

    /// <summary>The agent's workload identity.</summary>
    public TestAgentCredential Credential { get; } = new();

    /// <summary>The agent's clock: advance it to pass a handoff's SLA without waiting.</summary>
    public ManualClock Clock { get; } = new();

    /// <summary>Extra settings applied over the test defaults; set them before the host first starts.</summary>
    public Dictionary<string, string?> Settings { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The agent's options.</summary>
    public AgentOptions Options => Services.GetRequiredService<IOptions<AgentOptions>>().Value;

    /// <summary>The handoff primitive (to run the SLA sweep without waiting).</summary>
    public HandoffService Handoffs => Services.GetRequiredService<HandoffService>();

    /// <summary>Audit events delivered so far.</summary>
    public IReadOnlyList<AuditEvent> Audit => [.. Services.GetRequiredKeyedService<InMemoryEventTransport>("Audit").Delivered];

    /// <summary>
    /// Waits for an audit event (the sink delivers asynchronously).
    /// </summary>
    /// <param name="match">Predicate.</param>
    /// <returns>The event.</returns>
    /// <exception cref="TimeoutException">When none arrives within two seconds.</exception>
    public async Task<AuditEvent> AuditEventAsync(Func<AuditEvent, bool> match)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (Audit.LastOrDefault(match) is { } found) return found;
            await Task.Delay(10);
        }

        throw new TimeoutException("No matching audit event was delivered.");
    }

    /// <summary>
    /// Mints a person's token for the agent's API.
    /// </summary>
    /// <param name="persona">Persona.</param>
    /// <param name="subject">Subject id (defaults to one per persona).</param>
    /// <param name="audience">Audience override (to test audience binding).</param>
    /// <returns>The token.</returns>
    public string PersonToken(string persona, string? subject = null, string? audience = null) =>
        People.Token(subject ?? $"person-{persona}", audience ?? Audience, new Dictionary<string, object> { ["persona"] = persona, ["scope"] = ApiScope });

    /// <summary>
    /// Mints a staff member's token for the agent's API, carrying the receiving roles they hold in <c>roles</c>.
    /// </summary>
    /// <param name="persona">Staff persona.</param>
    /// <param name="subject">Subject id.</param>
    /// <param name="roles">Receiving roles the staff member holds.</param>
    /// <returns>The token.</returns>
    public string StaffToken(string persona, string subject, params string[] roles) =>
        People.Token(subject, Audience, new Dictionary<string, object> { ["persona"] = persona, ["scope"] = ApiScope, ["roles"] = roles });

    /// <summary>
    /// The evaluation harness's tokens: a person token per persona from the test issuer.
    /// </summary>
    public IHarnessTokens HarnessTokens => new PersonaTokens(this);

    /// <summary>
    /// Runs one turn as a person.
    /// </summary>
    /// <param name="token">The person's token.</param>
    /// <param name="conversationId">Conversation id.</param>
    /// <param name="message">Message.</param>
    /// <returns>The result.</returns>
    public async Task<TurnResult> TurnAsync(string token, string conversationId, string message)
    {
        using var client = Client(token);
        using var response = await client.PostAsJsonAsync($"/v1/conversations/{conversationId}/turns", new { message });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TurnResult>(JsonSerializerOptions.Web))!;
    }

    /// <summary>
    /// Runs one streamed turn as a person.
    /// </summary>
    /// <param name="token">The person's token.</param>
    /// <param name="conversationId">Conversation id.</param>
    /// <param name="message">Message.</param>
    /// <returns>The text pieces as they arrived, and the result.</returns>
    public async Task<(IReadOnlyList<string> Text, TurnResult Result)> StreamAsync(string token, string conversationId, string message)
    {
        using var client = Client(token);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/conversations/{conversationId}/turns") { Content = JsonContent.Create(new { message }) };
        request.Headers.Accept.ParseAdd("text/event-stream");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        var text = new List<string>();
        TurnResult? result = null;
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        string? type = null;
        while (await reader.ReadLineAsync() is { } line)
        {
            if (line.StartsWith("event: ", StringComparison.Ordinal)) type = line[7..];
            else if (line.StartsWith("data: ", StringComparison.Ordinal) && type == "text") text.Add(JsonDocument.Parse(line[6..]).RootElement.GetProperty("text").GetString()!);
            else if (line.StartsWith("data: ", StringComparison.Ordinal) && type == "result") result = JsonSerializer.Deserialize<TurnResult>(line[6..], JsonSerializerOptions.Web);
        }

        return (text, result ?? throw new InvalidOperationException("The stream ended without a result."));
    }

    /// <summary>
    /// A client of the agent's API that presents a person's token.
    /// </summary>
    /// <param name="token">The person's token.</param>
    /// <returns>The client.</returns>
    public HttpClient Client(string token)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Agent:Audience"] = Audience,
            ["Agent:Environment"] = "test",
            ["Agent:ExposeTrajectory"] = "true",
            ["Agent:LlmGateway:Endpoint"] = "https://llm-gateway.test/",
            ["Agent:LlmGateway:Scope"] = "api://llm-gateway/.default",
            ["Agent:McpGateway:Endpoint"] = FakeMcpGateway.Endpoint.ToString(),
            ["Agent:McpGateway:Scope"] = "api://mcp-gateway/.default",
            ["Handoff:Source"] = "Registry",
            ["Handoff:Registry:Endpoint"] = "https://registry.test/",
            ["Handoff:Registry:Scope"] = "api://registry/.default",
            ["Handoff:RoutesCacheFor"] = "00:00:00",
            ["Agent:Conversation:EncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["IdentityProviders:0:Id"] = "people",
            ["IdentityProviders:0:Type"] = "oidc",
            ["IdentityProviders:0:Issuer"] = People.Issuer,
            ["IdentityProviders:0:Roles:0"] = nameof(TokenRole.Subject),
            ["IdentityProviders:0:Audiences:0"] = Audience,
            ["IdentityProviders:0:RequiredScopes:0"] = ApiScope,
            ["State:Store"] = "InMemory",
            ["State:AllowInMemory"] = "true",
            ["Audit:Transport"] = "InMemory",
            ["Audit:FlushInterval"] = "00:00:00.010",
            ["Telemetry:SubjectHmacKey"] = "agent-test-subject-key-0123456789abcdef",
        }).AddInMemoryCollection(Settings));
        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient(PlatformIdentityServiceCollectionExtensions.MetadataClientName).ConfigurePrimaryHttpMessageHandler(() => new TestIssuers(People));
            services.AddHttpClient<LlmGatewayClient>().ConfigurePrimaryHttpMessageHandler(() => Llm);
            services.AddHttpClient(McpGatewayClient.GatewayName).ConfigurePrimaryHttpMessageHandler(() => Mcp.CreateHandler());
            services.AddHttpClient(HandoffService.ClientName).ConfigurePrimaryHttpMessageHandler(() => Channel);
            services.AddHttpClient(RegistryHandoffRoutes.ClientName).ConfigurePrimaryHttpMessageHandler(() => Registry);
            foreach (var name in new[] { nameof(LlmGatewayClient), HandoffService.ClientName, RegistryHandoffRoutes.ClientName })
            {
                services.Configure<HttpStandardResilienceOptions>($"{name}-standard", options =>
                {
                    options.Retry.MaxRetryAttempts = 1;
                    options.Retry.Delay = TimeSpan.FromMilliseconds(1);
                });
            }

            services.PostConfigure<HandoffOptions>(handoff =>
            {
                foreach (var channel in handoff.Channels.Values) channel.Endpoint = new Uri("https://handoff.test/channel");
            });
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            services.RemoveAll<IAgentCredential>();
            services.AddSingleton<IAgentCredential>(Credential);
            services.RemoveAll<IPromptStore>();
            services.AddSingleton<IPromptStore>(Prompts);
        });
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (_mcp.IsValueCreated) await _mcp.Value.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// A plain SHA-256 of a string, for tests that check storage keys are not guessable from an identifier (they are
    /// keyed pseudonyms, never this).
    /// </summary>
    /// <param name="value">Value.</param>
    /// <returns>Hex SHA-256.</returns>
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>
    /// Harness tokens minted by the test issuer.
    /// </summary>
    /// <param name="host">The host.</param>
    private sealed class PersonaTokens(AgentTestHost<TEntry> host) : IHarnessTokens
    {
        /// <inheritdoc />
        public string For(string persona) => host.PersonToken(persona);
    }
}
