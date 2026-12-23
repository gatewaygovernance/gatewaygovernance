using Gateway.Host;
using Gateway.Identity;
using Gateway.Routing.Backend;
using Gateway.TestSupport;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Audit;
using Platform.Identity;
using Platform.Policy;
using Platform.Policy.Client;

namespace Gateway.LoadHarness;

/// <summary>
/// Hosts the full gateway pipeline (identity, sessions, policy cache, enforcement, rate limiting, routing) against test
/// doubles for the IdPs, registry and backend, and exposes <c>/harness/tokens</c> so k6 can authenticate.
/// Environment: <c>HARNESS_REDIS</c> runs shared state on Redis instead of memory; <c>HARNESS_FORWARDING</c>
/// (<c>passthrough-mtls</c> or <c>token-exchange</c>) picks the credential forwarding strategy;
/// <c>HARNESS_EXCHANGE_CACHE=off</c> disables the exchanged-token cache so every call performs an exchange against the
/// stub IdP, whose response delay is <c>HARNESS_IDP_DELAY_MS</c> (default 0); <c>HARNESS_RESULT_TEXT</c> sets the
/// backend's result text (e.g. one containing contact PII to exercise flag-mode inspection); <c>HARNESS_FANOUT=1</c>
/// spreads three granted tools across three servers (k6 <c>TOOLS</c> rotates through them).
/// </summary>
public static class HarnessProgram
{
    /// <summary>Principal of the load-test agent.</summary>
    public const string AgentPrincipal = "spn-load";

    /// <summary>
    /// Starts the harness.
    /// </summary>
    /// <param name="args">Command-line arguments (e.g. <c>--urls</c>).</param>
    /// <returns>A task that completes on shutdown.</returns>
    public static async Task Main(string[] args)
    {
        var agentIssuer = new TestIssuer(TestDefaults.AgentIssuer, TestDefaults.AgentClaims);
        var humanIssuer = new TestIssuer(TestDefaults.HumanIssuer);
        var metadata = new StubHttpHandler();
        agentIssuer.Publish(metadata);
        humanIssuer.Publish(metadata);

        var forwarding = Environment.GetEnvironmentVariable("HARNESS_FORWARDING") ?? "passthrough-mtls";
        var idpDelay = TimeSpan.FromMilliseconds(int.Parse(Environment.GetEnvironmentVariable("HARNESS_IDP_DELAY_MS") ?? "0", System.Globalization.CultureInfo.InvariantCulture));
        metadata.Handle(ExchangeEndpoint, async _ =>
        {
            await Task.Delay(idpDelay);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"access_token":"exchanged-{{Guid.NewGuid():N}}","expires_in":300,"token_type":"Bearer"}""", System.Text.Encoding.UTF8, "application/json"),
            };
        });

        var policies = new FakePolicyProvider();
        var policy = TestPolicies.ClaimsAgent(AgentPrincipal, forwarding: forwarding, toolCallsPerMinute: 100_000_000) with { AgentCallsPerMinute = 100_000_000 };
        policies.Set(Environment.GetEnvironmentVariable("HARNESS_FANOUT") == "1" ? FanOut(policy, forwarding) : policy);

        // A test host: the audit sinks are in memory, which a production host refuses (ADR-0006).
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, EnvironmentName = AuditServiceCollectionExtensions.TestingEnvironment });
        builder.Configuration.AddInMemoryCollection(Settings(
            Environment.GetEnvironmentVariable("HARNESS_REDIS"),
            Environment.GetEnvironmentVariable("HARNESS_EXCHANGE_CACHE") != "off"));
        builder.AddMcpGateway();
        builder.Services.AddHttpClient(PlatformIdentityServiceCollectionExtensions.MetadataClientName).ConfigurePrimaryHttpMessageHandler(() => metadata);
        builder.Services.AddHttpClient(GatewayIdentityServiceCollectionExtensions.ExchangeClientName).ConfigurePrimaryHttpMessageHandler(() => metadata);
        builder.Services.AddHttpClient(McpBackendClient.ClientName).ConfigurePrimaryHttpMessageHandler(() => new InstantBackendHandler(Environment.GetEnvironmentVariable("HARNESS_RESULT_TEXT") ?? "Claim C1: status paid"));
        builder.Services.RemoveAll<IPolicySource>();
        builder.Services.AddSingleton<IPolicySource>(policies);

        var app = builder.Build();
        app.UseMcpGateway();
        app.MapGet("/harness/tokens", () => new
        {
            actor = agentIssuer.Token(AgentPrincipal, lifetime: TimeSpan.FromHours(2)),
            subject = humanIssuer.Token("human-1", claims: new Dictionary<string, object> { ["persona"] = TestPolicies.Persona }, lifetime: TimeSpan.FromHours(2)),
        });
        await app.RunAsync();
    }

    /// <summary>
    /// Grants three tools on three different servers (all served by the instant backend).
    /// </summary>
    private static EffectivePolicyDto FanOut(EffectivePolicyDto policy, string forwarding)
    {
        (string Key, string Tool, string[] Classes)[] placements =
        [
            ("claims-mcp", "claims_lookup", ["claims"]),
            ("formulary-mcp", "formulary_search", ["formulary"]),
            ("member-mcp", "member_contact", ["eligibility"]),
        ];
        return policy with
        {
            Grants = placements.Select(p => new PolicyGrantDto(TestPolicies.Persona, p.Key, p.Tool, p.Classes, 100_000_000)).ToList(),
            Servers = placements.Select(p => TestPolicies.Server(forwarding, p.Key, $"https://{p.Key}.test/mcp")).ToList(),
        };
    }

    /// <summary>Token endpoint of the stub human IdP.</summary>
    private const string ExchangeEndpoint = TestDefaults.HumanIssuer + "/token";

    /// <summary>
    /// Gateway configuration for the harness.
    /// </summary>
    private static Dictionary<string, string?> Settings(string? redis, bool exchangeCache) => new()
    {
        ["Logging:LogLevel:Default"] = "Warning",
        ["Gateway:Environment"] = "prod",
        ["Gateway:PublicBaseUrl"] = "http://localhost:5099",
        ["State:Store"] = redis is null ? "InMemory" : "Redis",
        ["State:AllowInMemory"] = "true",
        ["State:RedisConnectionString"] = redis,
        ["Messaging:Provider"] = "InMemory",
        ["Audit:Transport"] = "InMemory",
        ["Messaging:SubscriptionName"] = "harness",
        ["Backend:RequireMutualTls"] = "false",
        ["Integrations:Policy"] = "registry",
        ["Registry:BaseUrl"] = "https://registry.invalid",
        ["Registry:AuthMode"] = "None",
        ["Admin:Port"] = "0",
        ["IdentityProviders:0:Id"] = "agents",
        ["IdentityProviders:0:Type"] = "oidc",
        ["IdentityProviders:0:Issuer"] = TestDefaults.AgentIssuer,
        ["IdentityProviders:0:Audiences:0"] = TestDefaults.Audience,
        ["IdentityProviders:0:Roles:0"] = "Actor",
        ["IdentityProviders:0:RequiredScopes:0"] = TestDefaults.AgentScope,
        ["IdentityProviders:1:Id"] = "humans",
        ["IdentityProviders:1:Type"] = "oidc",
        ["IdentityProviders:1:Issuer"] = TestDefaults.HumanIssuer,
        ["IdentityProviders:1:Audiences:0"] = TestDefaults.Audience,
        ["IdentityProviders:1:Roles:0"] = "Subject",
        ["IdentityProviders:1:AllowUnscopedTokens"] = "true",
        ["TokenExchange:MaxCacheTtl"] = exchangeCache ? "00:05:00" : "00:00:00",
        ["TokenExchange:Clients:0:SubjectProviderId"] = "humans",
        ["TokenExchange:Clients:0:TokenEndpoint"] = ExchangeEndpoint,
        ["TokenExchange:Clients:0:ClientId"] = "mcp-gateway",
        ["TokenExchange:Clients:0:ClientSecret"] = "harness-only-secret",
    };
}
