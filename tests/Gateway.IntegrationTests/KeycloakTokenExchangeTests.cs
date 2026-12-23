using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Gateway.Identity.Exchange;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;
using Microsoft.IdentityModel.JsonWebTokens;
using Testcontainers.Keycloak;

namespace Gateway.IntegrationTests;

/// <summary>
/// Starts Keycloak 26.3 with the dev <c>member-portal</c> realm (deploy/keycloak/realm-members.json).
/// </summary>
public sealed class KeycloakFixture : IAsyncLifetime
{
    /// <summary>Realm with standard token exchange enabled for the gateway client.</summary>
    public const string Realm = "member-portal";

    private readonly KeycloakContainer _container = new KeycloakBuilder("quay.io/keycloak/keycloak:26.3")
        .WithResourceMapping(RepositoryPaths.Resolve("deploy", "keycloak", "realm-members.json"), "/opt/keycloak/data/import/")
        .WithCommand("--import-realm")
        .Build();

    /// <summary>Keycloak base URL.</summary>
    public string BaseUrl => _container.GetBaseAddress().TrimEnd('/');

    /// <summary>Realm issuer.</summary>
    public string Issuer => $"{BaseUrl}/realms/{Realm}";

    /// <summary>Realm token endpoint.</summary>
    public string TokenEndpoint => $"{Issuer}/protocol/openid-connect/token";

    /// <inheritdoc />
    public Task InitializeAsync() => _container.StartAsync();

    /// <inheritdoc />
    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>
    /// Signs the dev pharmacist in through the member app (password grant, dev realm only) and returns the access token,
    /// whose audience includes <c>mcp-gateway</c>.
    /// </summary>
    /// <returns>The access token.</returns>
    public async Task<string> MemberTokenAsync()
    {
        using var http = new HttpClient();
        var response = await http.PostAsync(TokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["client_id"] = "member-app",
            ["username"] = "pharmacist",
            ["password"] = "dev-only-pharmacist",
        }));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!["access_token"]!.ToString();
    }
}

/// <summary>
/// Token exchange against a real Keycloak (plan item 3.13): the gateway exchanges a member's token for one whose
/// audience is the claims server only, and that is the only credential the backend receives.
/// </summary>
/// <param name="keycloak">Keycloak fixture.</param>
public sealed class KeycloakTokenExchangeTests(KeycloakFixture keycloak) : GatewayTestBase, IClassFixture<KeycloakFixture>
{
    private const string ClaimsAudience = "claims-mcp";

    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["IdentityProviders:1:Type"] = "keycloak",
        ["IdentityProviders:1:BaseUrl"] = keycloak.BaseUrl,
        ["IdentityProviders:1:Realm"] = KeycloakFixture.Realm,
        ["IdentityProviders:1:RequireHttpsMetadata"] = "false",
        ["TokenExchange:Clients:0:SubjectProviderId"] = "humans",
        ["TokenExchange:Clients:0:Type"] = "rfc8693",
        ["TokenExchange:Clients:0:TokenEndpoint"] = keycloak.TokenEndpoint,
        ["TokenExchange:Clients:0:ClientId"] = "mcp-gateway",
        ["TokenExchange:Clients:0:ClientSecret"] = "dev-only-gateway-exchange-secret",
        ["TokenExchange:Clients:0:RequireHttps"] = "false",
    };

    /// <summary>Keycloak issues a token for the claims server only, for the same human, scoped to the tool.</summary>
    [Fact]
    public async Task Keycloak_IssuesAudienceBoundToken()
    {
        var member = await keycloak.MemberTokenAsync();
        var client = new Rfc8693TokenExchangeClient(ExchangeOptions(), new HttpClient(), TimeProvider.System);

        var exchanged = await client.ExchangeAsync(new TokenExchangeRequest(member, "unused-actor", ClaimsAudience, "claims_lookup.read"), CancellationToken.None);

        var token = new JsonWebToken(exchanged.AccessToken);
        Assert.Equal([ClaimsAudience], token.Audiences);
        Assert.Equal(new JsonWebToken(member).Subject, token.Subject);
        Assert.Contains("claims_lookup.read", token.GetClaim("scope").Value.Split(' '));
        Assert.Equal("mcp-gateway", token.GetClaim("azp").Value);
    }

    /// <summary>End to end: a Keycloak member's call reaches the backend with the exchanged token, never the member's own.</summary>
    [Fact]
    public async Task Gateway_ForwardsKeycloakExchangedToken()
    {
        Gateway.IdpMetadata.Fallback = new HttpClientHandler();
        var member = await keycloak.MemberTokenAsync();
        Gateway.Policies.Set(TestPolicies.ClaimsAgent(AgentPrincipal, forwarding: TokenExchangeForwardingStrategy.StrategyName) with
        {
            Servers = [TestPolicies.Server(TokenExchangeForwardingStrategy.StrategyName) with { TokenAudience = ClaimsAudience }],
        });
        var client = new McpTestClient(Gateway.CreateClient(), Gateway.AgentIssuer.Token(AgentPrincipal), member);
        await client.InitializeAsync();

        var reply = await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C9" });

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.All(Backend.Requests, r =>
        {
            var forwarded = new JsonWebToken(r.Authorization!["Bearer ".Length..]);
            Assert.Equal([ClaimsAudience], forwarded.Audiences);
            Assert.NotEqual(member, forwarded.EncodedToken);
            Assert.Equal(AgentPrincipal, r.AgentPrincipal);
        });
    }

    /// <summary>
    /// Exchange client settings for the gateway's Keycloak client.
    /// </summary>
    private TokenExchangeClientOptions ExchangeOptions() => new()
    {
        SubjectProviderId = "humans",
        TokenEndpoint = keycloak.TokenEndpoint,
        ClientId = "mcp-gateway",
        ClientSecret = "dev-only-gateway-exchange-secret",
        RequireHttps = false,
    };
}
