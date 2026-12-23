using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.Identity.Exchange;
using Gateway.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Gateway.IntegrationTests;

/// <summary>
/// <c>token-exchange</c> forwarding through the full pipeline (ADR-0002, plan items 3.13–3.14): the backend receives only
/// an audience-bound token from the subject's IdP plus the agent principal; exchanges are cached in process, fail
/// closed, and are evicted when the agent is suspended.
/// </summary>
public sealed class TokenExchangeForwardingTests : GatewayTestBase
{
    private static readonly Guid AgentId = Guid.NewGuid();
    private readonly List<Dictionary<string, string>> _exchanges = [];

    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["TokenExchange:Clients:0:SubjectProviderId"] = "humans",
        ["TokenExchange:Clients:0:Type"] = "rfc8693",
        ["TokenExchange:Clients:0:TokenEndpoint"] = TestGatewayFactory.ExchangeEndpoint,
        ["TokenExchange:Clients:0:ClientId"] = "mcp-gateway",
        ["TokenExchange:Clients:0:ClientSecret"] = "test-only-secret",
    };

    /// <summary>The backend sees the exchanged token and agent principal only; one exchange serves the session.</summary>
    [Fact]
    public async Task Backend_ReceivesAudienceBoundTokenOnly()
    {
        ScriptIdp(HttpStatusCode.OK);
        var client = await ExchangeAgentAsync();

        await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C1" });
        var second = await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C2" });

        Assert.Equal(HttpStatusCode.OK, second.Status);
        Assert.All(Backend.Requests, r =>
        {
            Assert.Equal("Bearer exchanged-1", r.Authorization);
            Assert.True(string.IsNullOrEmpty(r.SubjectToken));
            Assert.Equal(AgentPrincipal, r.AgentPrincipal);
        });
        var exchange = Assert.Single(_exchanges);
        Assert.Equal(("api://claims-mcp", "claims_lookup.read"), (exchange["audience"], exchange["scope"]));
        Assert.False(exchange.ContainsKey("actor_token"));
    }

    /// <summary>A refused exchange fails closed: nothing reaches the backend, no passthrough fallback.</summary>
    [Fact]
    public async Task RefusedExchange_FailsClosed()
    {
        ScriptIdp(HttpStatusCode.BadRequest);
        var client = await ExchangeAgentAsync();

        var reply = await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C1" });

        Assert.Equal((HttpStatusCode.ServiceUnavailable, "credential_exchange_failed"), (reply.Status, reply.Reason));
        Assert.Empty(Backend.Requests);
    }

    /// <summary>A human from an IdP without an exchange client cannot reach a token-exchange server.</summary>
    [Fact]
    public async Task SubjectFromIdpWithoutExchangeClient_FailsClosed()
    {
        ScriptIdp(HttpStatusCode.OK);
        Gateway.Policies.Set(TestPolicies.ClaimsAgent(AgentPrincipal, forwarding: TokenExchangeForwardingStrategy.StrategyName, agentId: AgentId));
        var assertion = Gateway.SamlIssuer.Assertion("member-7", attributes: new Dictionary<string, string> { ["persona"] = TestPolicies.Persona });
        var client = new McpTestClient(Gateway.CreateClient(), Gateway.AgentIssuer.Token(AgentPrincipal), assertion);
        await client.InitializeAsync();

        var reply = await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C1" });

        Assert.Equal("credential_exchange_failed", reply.Reason);
        Assert.Empty(_exchanges);
    }

    /// <summary>Suspending the agent evicts its exchanged tokens on the replica that refuses it.</summary>
    [Fact]
    public async Task Suspension_EvictsExchangedTokens()
    {
        ScriptIdp(HttpStatusCode.OK);
        var cache = Gateway.Services.GetRequiredService<ExchangedTokenCache>();
        var client = await ExchangeAgentAsync();
        await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C1" });
        Assert.Equal(1, cache.Count);

        await Gateway.Admin().PutAsJsonAsync($"/admin/v1/enforcement/agents/{AgentId}", new { level = "Suspended", reason = "Investigation" });
        var reply = await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C2" });

        Assert.Equal("agent_suspended", reply.Reason);
        Assert.Equal(0, cache.Count);
    }

    /// <summary>
    /// Registers the default agent on a token-exchange server and initializes a session.
    /// </summary>
    private async Task<McpTestClient> ExchangeAgentAsync()
    {
        Gateway.Policies.Set(TestPolicies.ClaimsAgent(AgentPrincipal, forwarding: TokenExchangeForwardingStrategy.StrategyName, agentId: AgentId));
        return await InitializedAgentAsync();
    }

    /// <summary>
    /// Scripts the human IdP's token endpoint: records each exchange and answers with the given status.
    /// </summary>
    private void ScriptIdp(HttpStatusCode status) => Gateway.IdpMetadata.Handle(TestGatewayFactory.ExchangeEndpoint, async request =>
    {
        var form = (await request.Content!.ReadAsStringAsync()).Split('&').Select(p => p.Split('='))
            .ToDictionary(p => WebUtility.UrlDecode(p[0]), p => WebUtility.UrlDecode(p[1]));
        lock (_exchanges) _exchanges.Add(form);
        var body = status == HttpStatusCode.OK
            ? new JsonObject { ["access_token"] = $"exchanged-{_exchanges.Count}", ["expires_in"] = 300, ["token_type"] = "Bearer" }
            : new JsonObject { ["error"] = "invalid_grant" };
        return new HttpResponseMessage(status) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
    });
}
