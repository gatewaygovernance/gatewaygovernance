using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.Agents;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// ADR-0016 slice 1 through the API: evaluations are recorded and shown to sponsors, and the delegation check allows
/// only calls between distinct active agents.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class RuntimePrerequisiteTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>The latest evaluation is listed and appears in the sponsor view.</summary>
    [Fact]
    public async Task Evaluations_AreRecordedAndShown()
    {
        var agent = await Scenario.ActiveAgentAsync("eval", "spn-eval");
        var sponsor = await As(TestUsers.Reader).SendOkAsync<Contracts.People.PersonResponse>(HttpMethod.Get, $"/v1/persons/{agent.SponsorId}");
        await As(TestUsers.IdentityAdmin).SendOkAsync<Contracts.People.PersonResponse>(
            HttpMethod.Put, $"/v1/persons/{sponsor.Id}", new Contracts.People.PersonRequest(sponsor.DisplayName, sponsor.Email, "idp", TestUsers.Reader.Subject));

        await As(TestUsers.Pipeline).SendOkAsync<EvaluationResponse>(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/evaluations", new EvaluationRequest("golden", 0.81, "claims-v2", "qa@example.test", DateTimeOffset.UtcNow.AddDays(-2), null));
        await As(TestUsers.Pipeline).SendOkAsync<EvaluationResponse>(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/evaluations", new EvaluationRequest("golden", 0.94, "claims-v3", "qa@example.test", DateTimeOffset.UtcNow.AddMinutes(-5), "https://ci.example/run/1"));

        var listed = await As(TestUsers.Reader).SendOkAsync<List<EvaluationResponse>>(HttpMethod.Get, $"/v1/agents/{agent.Id}/evaluations");
        var mine = Assert.Single(await As(TestUsers.Reader).SendOkAsync<List<SponsoredAgentDto>>(HttpMethod.Get, "/v1/me/agents"));

        Assert.Equal([0.94, 0.81], listed.Select(e => e.Score));
        Assert.Equal(0.94, mine.EvaluationScore);
    }

    /// <summary>Delegation is allowed between active agents only.</summary>
    [Fact]
    public async Task Delegation_RequiresActiveAgents()
    {
        var caller = await Scenario.ActiveAgentAsync("orchestrator", "spn-orchestrator");
        var callee = await Scenario.ActiveAgentAsync("worker", "spn-worker");
        var gateway = As(TestUsers.Gateway);

        Assert.Equal(new DelegationDecision(true, null), await gateway.SendOkAsync<DelegationDecision>(HttpMethod.Get, $"/v1/gateway/delegations/spn-orchestrator/{callee.ExternalKey}"));
        Assert.Equal("self_delegation", (await gateway.SendOkAsync<DelegationDecision>(HttpMethod.Get, $"/v1/gateway/delegations/spn-orchestrator/{caller.ExternalKey}")).Reason);
        Assert.Equal("callee_unknown", (await gateway.SendOkAsync<DelegationDecision>(HttpMethod.Get, "/v1/gateway/delegations/spn-orchestrator/nobody")).Reason);

        await As(TestUsers.Approver).SendOkAsync<AgentResponse>(HttpMethod.Post, $"/v1/agents/{callee.Id}/transitions", new TransitionRequest(LifecycleState.Suspended, "incident"));
        Assert.Equal("callee_not_active", (await gateway.SendOkAsync<DelegationDecision>(HttpMethod.Get, $"/v1/gateway/delegations/spn-orchestrator/{callee.ExternalKey}")).Reason);
    }
}
