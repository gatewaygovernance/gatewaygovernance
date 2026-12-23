using System.Net;
using Platform.Policy;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Api.Security;
using Registry.Contracts.AccessContracts;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// ADR-0021 through the API: handoff routes are approved with the contract, reach the gateway policy, and an agent reads
/// its own routes and tier with its workload identity (<c>/v1/self/handoff</c>), and nobody else's.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class HandoffTermsTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    private static readonly ContractHandoffRouteDto StaffRoute = new("pharmacy_user", "pharmacy-support", "pharmacy-queue", 30, "hold", TranscriptAllowed: true);

    /// <summary>Approved routes reach the policy and the agent's own view; the agent role sees only itself.</summary>
    [Fact]
    public async Task ApprovedRoutes_ReachTheAgent()
    {
        var agent = await Scenario.ActiveAgentAsync("handoff", "spn-handoff");
        var server = await Scenario.ActiveServerAsync("claims-handoff", agent.SponsorId);
        await ApproveAsync(agent.Id, ScenarioBuilder.Terms(server.Key) with { Handoff = [StaffRoute] });

        var policy = await As(TestUsers.Gateway).SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-handoff");
        var self = await As(new TestUser("spn-handoff", RegistryRoles.Agent)).SendOkAsync<AgentHandoffTermsDto>(HttpMethod.Get, "/v1/self/handoff");
        var stranger = await As(new TestUser("spn-unknown", RegistryRoles.Agent)).SendAsync(HttpMethod.Get, "/v1/self/handoff");
        var gateway = await As(TestUsers.Gateway).SendAsync(HttpMethod.Get, "/v1/self/handoff");

        var expected = new PolicyHandoffRouteDto("pharmacy_user", "pharmacy-support", "pharmacy-queue", 30, "hold", true, false);
        Assert.Equal(expected, Assert.Single(policy.Handoff!));
        Assert.Equal(("agent-handoff", expected), (self.AgentKey, Assert.Single(self.Routes)));
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, gateway.StatusCode);
    }

    /// <summary>A contract whose routes leave a granted persona without one is refused.</summary>
    [Fact]
    public async Task IncompleteRoutes_AreRefused()
    {
        var agent = await Scenario.ActiveAgentAsync("handoff-gap", "spn-handoff-gap");
        var server = await Scenario.ActiveServerAsync("claims-handoff-gap", agent.SponsorId);
        var terms = ScenarioBuilder.Terms(server.Key) with { Handoff = [StaffRoute with { Persona = "member" }] };

        var refused = await As(TestUsers.Pipeline).SendAsync(HttpMethod.Post, $"/v1/agents/{agent.Id}/contracts", terms);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("contract.handoff_persona_unknown", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Drafts, submits, reviews and approves a contract with three different people.
    /// </summary>
    private async Task ApproveAsync(Guid agentId, ContractTermsRequest terms)
    {
        var draft = await As(TestUsers.Pipeline).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/agents/{agentId}/contracts", terms);
        await As(TestUsers.Pipeline).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/submit");
        await As(TestUsers.ComplianceReviewer).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/review", new ReviewRequest(true, null));
        await As(TestUsers.Approver).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/approval", new ApprovalDecisionRequest(true, "ok"));
    }
}
