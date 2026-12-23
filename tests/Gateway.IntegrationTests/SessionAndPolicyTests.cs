using System.Net;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.IntegrationTests.RedTeam;
using Gateway.TestSupport;

namespace Gateway.IntegrationTests;

/// <summary>
/// Session binding (session-binding) and agent-level policy checks (registration, environment, lifecycle, registry outage).
/// </summary>
public sealed class SessionAndPolicyTests : GatewayTestBase
{
    /// <summary>Another agent presenting a stolen session id is refused.</summary>
    [Fact]
    public async Task SessionReuse_ByAnotherAgent_IsRefused()
    {
        Gateway.Policies.Set(TestPolicies.ClaimsAgent("spn-other-agent"));
        var owner = await InitializedAgentAsync();
        var thief = Gateway.Agent("spn-other-agent");
        thief.SessionId = owner.SessionId;
        thief.ProtocolVersion = owner.ProtocolVersion;

        var reply = await thief.ListToolsAsync();

        Assert.Equal(HttpStatusCode.Forbidden, reply.Status);
        Assert.Equal("session_mismatch", reply.Reason);
    }

    /// <summary>Two people acting through one agent session never share a legacy backend's session state.</summary>
    [Fact]
    public async Task LegacyBackendSessions_AreKeptPerSubject()
    {
        Backend.LegacyOnly = true;
        var first = await InitializedAgentAsync();
        var second = new McpTestClient(Gateway.CreateClient(), Gateway.AgentIssuer.Token(AgentPrincipal), Gateway.SubjectToken(subject: "human-2"))
        {
            SessionId = first.SessionId,
            ProtocolVersion = first.ProtocolVersion,
        };

        var replies = new[]
        {
            await first.CallToolAsync("claims_lookup", new System.Text.Json.Nodes.JsonObject { ["claimId"] = "C1" }),
            await second.CallToolAsync("claims_lookup", new System.Text.Json.Nodes.JsonObject { ["claimId"] = "C2" }),
            await first.CallToolAsync("claims_lookup", new System.Text.Json.Nodes.JsonObject { ["claimId"] = "C3" }),
        };

        Assert.All(replies, r => Assert.Equal(HttpStatusCode.OK, r.Status));
        Assert.Equal(2, Backend.Protocols.Count(p => p.ProtocolVersion.Length == 0));
    }

    /// <summary>Unregistered agent identities cannot even initialize.</summary>
    [Fact]
    public async Task UnregisteredAgent_IsRefused()
    {
        var reply = await Gateway.Agent("spn-unknown").InitializeAsync();

        Assert.Equal(HttpStatusCode.Forbidden, reply.Status);
        Assert.Equal("agent_not_registered", reply.Reason);
    }

    /// <summary>An identity registered for staging cannot use the production gateway.</summary>
    [Fact]
    public async Task OtherEnvironmentAgent_IsRefused()
    {
        Gateway.Policies.Set(TestPolicies.ClaimsAgent("spn-staging", environment: "staging"));

        var reply = await Gateway.Agent("spn-staging").InitializeAsync();

        Assert.Equal("environment_mismatch", reply.Reason);
    }

    /// <summary>An active agent whose identity in this environment is suspended is refused (ADR-0012).</summary>
    [Fact]
    [Trait(RedTeamScenarios.Category, RedTeamScenarios.Value)]
    [Trait(RedTeamScenarios.Scenario, RedTeamScenarios.OrphanedAgent)]
    public async Task SuspendedIdentity_IsRefused()
    {
        Gateway.Policies.Set(TestPolicies.ClaimsAgent("spn-identity-suspended") with { IdentityState = "suspended" });

        var reply = await Gateway.Agent("spn-identity-suspended").InitializeAsync();

        Assert.Equal("identity_not_active", reply.Reason);
    }

    /// <summary>Suspended agents are refused.</summary>
    [Fact]
    [Trait(RedTeamScenarios.Category, RedTeamScenarios.Value)]
    [Trait(RedTeamScenarios.Scenario, RedTeamScenarios.OrphanedAgent)]
    public async Task SuspendedAgent_IsRefused()
    {
        Gateway.Policies.Set(TestPolicies.ClaimsAgent("spn-suspended", lifecycle: "suspended"));

        var reply = await Gateway.Agent("spn-suspended").InitializeAsync();

        Assert.Equal("agent_not_active", reply.Reason);
    }

    /// <summary>A registry outage does not stop enforcement while the cached policy is within its hard TTL (RG-N01).</summary>
    [Fact]
    public async Task RegistryDown_ServesCachedPolicy()
    {
        var client = await InitializedAgentAsync();
        Gateway.Policies.Down = true;

        var reply = await client.ListToolsAsync();

        Assert.Equal(HttpStatusCode.OK, reply.Status);
    }

    /// <summary>An unknown principal during a registry outage fails closed (nothing cached to rely on).</summary>
    [Fact]
    public async Task RegistryDown_WithoutCache_FailsClosed()
    {
        Gateway.Policies.Set(TestPolicies.ClaimsAgent("spn-uncached"));
        Gateway.Policies.Down = true;

        var reply = await Gateway.Agent("spn-uncached").InitializeAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, reply.Status);
        Assert.Equal("policy_unavailable", reply.Reason);
    }
}
