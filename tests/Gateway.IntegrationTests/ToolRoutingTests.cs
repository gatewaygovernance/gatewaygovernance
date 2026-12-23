using System.Net;
using System.Text.Json.Nodes;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.IntegrationTests.RedTeam;
using Gateway.TestSupport;

namespace Gateway.IntegrationTests;

/// <summary>
/// Tool discovery and invocation through the gateway: filtered views (MG-F02), default deny (contract-authorization), passthrough
/// forwarding of the dual token (MG-03), and fail-closed behaviour for unavailable forwarding or backends.
/// </summary>
public sealed class ToolRoutingTests : GatewayTestBase
{
    /// <summary>The agent sees only the tool its contract grants to the caller's persona.</summary>
    [Fact]
    public async Task ToolsList_ShowsOnlyGrantedTools()
    {
        var client = await InitializedAgentAsync();

        var reply = await client.ListToolsAsync();

        var names = reply.Result!["tools"]!.AsArray().Select(t => t!["name"]!.ToString()).ToList();
        Assert.Equal(["claims_lookup"], names);
    }

    /// <summary>A different persona sees nothing.</summary>
    [Fact]
    public async Task ToolsList_ForUngrantedPersona_IsEmpty()
    {
        var client = await InitializedAgentAsync(persona: "member");

        var reply = await client.ListToolsAsync();

        Assert.Empty(reply.Result!["tools"]!.AsArray());
    }

    /// <summary>A granted call reaches the backend and returns its result.</summary>
    [Fact]
    public async Task ToolsCall_RoutesToBackend()
    {
        var client = await InitializedAgentAsync();

        var reply = await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C12345678" });

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Contains("Claim C12345678", reply.Result!["content"]![0]!["text"]!.ToString());
    }

    /// <summary>Passthrough forwards both tokens byte-for-byte (MG-03).</summary>
    [Fact]
    public async Task Passthrough_ForwardsTokensUnchanged()
    {
        var actor = Gateway.AgentIssuer.Token(AgentPrincipal);
        var subject = Gateway.HumanIssuer.Token("human-1", claims: new Dictionary<string, object> { ["persona"] = TestPolicies.Persona });
        var client = new McpTestClient(Gateway.CreateClient(), actor, subject);
        await client.InitializeAsync();

        await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C1" });

        Assert.NotEmpty(Backend.Requests);
        Assert.All(Backend.Requests, r =>
        {
            Assert.Equal($"Bearer {actor}", r.Authorization);
            Assert.Equal(subject, r.SubjectToken);
        });
    }

    /// <summary>Ungranted and nonexistent tools are indistinguishable to the caller.</summary>
    [Theory]
    [InlineData("formulary_search")]
    [InlineData("does_not_exist")]
    [Trait(RedTeamScenarios.Category, RedTeamScenarios.Value)]
    [Trait(RedTeamScenarios.Scenario, RedTeamScenarios.ConfusedDeputy)]
    public async Task UngrantedOrUnknownTool_IsUnknown(string tool)
    {
        var client = await InitializedAgentAsync();

        var reply = await client.CallToolAsync(tool, new JsonObject());

        Assert.Equal("tool_unknown", reply.Reason);
        Assert.Empty(Backend.Requests);
    }

    /// <summary>No exchange client is configured for the subject's IdP, so token-exchange servers fail closed (no silent fallback to passthrough).</summary>
    [Fact]
    public async Task UnavailableForwardingStrategy_FailsClosed()
    {
        Gateway.Policies.Set(TestPolicies.ClaimsAgent("spn-exchange", forwarding: "token-exchange"));
        var client = Gateway.Agent("spn-exchange");
        await client.InitializeAsync();

        var reply = await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C1" });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, reply.Status);
        Assert.Equal("credential_exchange_failed", reply.Reason);
        Assert.Empty(Backend.Requests);
    }
}
