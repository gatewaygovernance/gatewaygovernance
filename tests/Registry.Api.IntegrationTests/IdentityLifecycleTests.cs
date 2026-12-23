using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Audit;
using Platform.Policy;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Api.Security;
using Registry.Contracts.AccessContracts;
using Registry.Contracts.Agents;
using Registry.Contracts.Audit;
using Registry.Contracts.People;
using Registry.Infrastructure.AuditPipeline;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// ADR-0012 slice 4 through the API: sponsor departure and reassignment, retirement with owner-confirmed credential
/// revocation, the recertification campaign, the sponsor view, lifecycle audit events and the last-seen feed.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class IdentityLifecycleTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    private readonly AdjustableClock _clock = new();

    /// <inheritdoc />
    protected override void ConfigureTestServices(IServiceCollection services)
    {
        services.RemoveAll<TimeProvider>();
        services.AddSingleton<TimeProvider>(_clock);
    }

    /// <summary>A departed sponsor not reassigned in time suspends the agent and leaves its credential revocation for the owner.</summary>
    [Fact]
    public async Task SponsorDeparture_SuspendsAfterGrace()
    {
        var agent = await Scenario.ActiveAgentAsync("departure", "spn-departure");

        Assert.Equal(HttpStatusCode.Forbidden, (await As(TestUsers.Editor).SendAsync(
            HttpMethod.Post, $"/v1/persons/{agent.SponsorId}/deactivation", new PersonDeactivationRequest("HR-1"))).StatusCode);
        var departure = await As(TestUsers.Pipeline).SendOkAsync<PersonDeactivationResponse>(
            HttpMethod.Post, $"/v1/persons/{agent.SponsorId}/deactivation", new PersonDeactivationRequest("HR-1"));
        Assert.Equal(agent.Id, Assert.Single(departure.Agents).AgentId);

        var early = await Sweep();
        _clock.Advance(TimeSpan.FromDays(8));
        var late = await Sweep();

        Assert.Equal(0, early.SponsorSuspensions);
        Assert.Equal(1, late.SponsorSuspensions);
        var suspended = await As(TestUsers.Reader).SendOkAsync<AgentResponse>(HttpMethod.Get, $"/v1/agents/{agent.Id}");
        Assert.Equal(LifecycleState.Suspended, suspended.LifecycleState);
        Assert.Equal(IdentityState.Suspended, Assert.Single(suspended.Environments).State);
        var pending = await As(TestUsers.Reader).SendOkAsync<List<CredentialRevocationDto>>(HttpMethod.Get, $"/v1/credential-revocations?status=pending&agentId={agent.Id}");
        Assert.Equal(("sponsor-departure", "external"), (Assert.Single(pending).Reason, pending[0].Adapter));

        var assigner = await As(TestUsers.IdentityAdmin).SendOkAsync<PersonResponse>(
            HttpMethod.Post, "/v1/persons", new PersonRequest("Assigner", "assigner@example.test", "idp", TestUsers.SponsorAssigner.Subject));
        var self = await As(TestUsers.SponsorAssigner).SendAsync(HttpMethod.Put, $"/v1/agents/{agent.Id}/sponsor", new SponsorReassignmentRequest(assigner.Id, "me"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, self.StatusCode);
        var successor = await Scenario.PersonAsync("successor@example.test");
        var reassigned = await As(TestUsers.SponsorAssigner).SendOkAsync<AgentResponse>(
            HttpMethod.Put, $"/v1/agents/{agent.Id}/sponsor", new SponsorReassignmentRequest(successor.Id, "new owner"));
        Assert.Equal((successor.Id, (DateTimeOffset?)null), (reassigned.SponsorId, reassigned.SponsorReassignmentDueAt));
    }

    /// <summary>Retirement denies at once, revokes contracts, waits for the owner's confirmation, then retires.</summary>
    [Fact]
    public async Task Retirement_DeniesThenWaitsForConfirmation()
    {
        var agent = await Scenario.ActiveAgentAsync("retire", "spn-retire");
        var server = await Scenario.ActiveServerAsync("claims-retire", agent.SponsorId);
        var contract = await Scenario.ApprovedContractAsync(agent.Id, server.Key);

        var transition = await As(new TestUser("approver-admin", RegistryRoles.Approver, RegistryRoles.Admin)).SendAsync(HttpMethod.Post, $"/v1/agents/{agent.Id}/transitions", new TransitionRequest(LifecycleState.Retired, "done"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, transition.StatusCode);
        Assert.Contains("lifecycle.use_retirement", await transition.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var started = await As(TestUsers.Admin).SendOkAsync<RetirementResponse>(HttpMethod.Post, $"/v1/agents/{agent.Id}/retirement", new RetirementRequest("decommissioned"));
        Assert.False(started.Retired);
        Assert.Equal(LifecycleState.Retiring, started.Agent.LifecycleState);
        Assert.Equal(IdentityState.Disabled, Assert.Single(started.Agent.Environments).State);
        var revocation = Assert.Single(started.Revocations);
        Assert.Equal("pending", revocation.Status);

        var policy = await As(TestUsers.Gateway).SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-retire");
        Assert.Equal(("retiring", 0), (policy.LifecycleState, policy.Grants.Count));
        var revoked = await As(TestUsers.Reader).SendOkAsync<AccessContractResponse>(HttpMethod.Get, $"/v1/contracts/{contract.Id}");
        Assert.Equal(ContractStatus.Revoked, revoked.Status);

        Assert.Equal(HttpStatusCode.Forbidden, (await As(TestUsers.Admin).SendAsync(HttpMethod.Post, $"/v1/credential-revocations/{revocation.Id}/confirmation")).StatusCode);
        await As(TestUsers.IdentityAdmin).SendOkAsync<CredentialRevocationDto>(HttpMethod.Post, $"/v1/credential-revocations/{revocation.Id}/confirmation");
        var done = await As(TestUsers.Reader).SendOkAsync<RetirementResponse>(HttpMethod.Get, $"/v1/agents/{agent.Id}/retirement");
        Assert.True(done.Retired);

        var trail = await As(TestUsers.Admin).SendOkAsync<List<AuditEventDto>>(HttpMethod.Get, $"/v1/audit?entityType=AgentLifecycle&entityId={agent.Id}");
        Assert.Contains(trail, e => e.Action == "identity.created");
        Assert.Contains(trail, e => e.Action == "credential.revocation_pending");
        Assert.Contains(trail, e => e.Action == "scope.changed");
        Assert.Equal(4, trail.Count(e => e.Action == "state.changed"));
    }

    /// <summary>The campaign lists due agents with new grants; a renewal restarts the clock; the sponsor sees the agent in their view.</summary>
    [Fact]
    public async Task Recertification_AndSponsorView()
    {
        var agent = await Scenario.ActiveAgentAsync("recert", "spn-recert");
        var server = await Scenario.ActiveServerAsync("claims-recert", agent.SponsorId);
        await Scenario.ApprovedContractAsync(agent.Id, server.Key);
        Assert.NotNull(agent.RecertificationDueAt);

        Assert.Empty(await As(TestUsers.Reader).SendOkAsync<List<RecertificationDueDto>>(HttpMethod.Get, "/v1/recertifications/due"));
        var due = Assert.Single(await As(TestUsers.Reader).SendOkAsync<List<RecertificationDueDto>>(HttpMethod.Get, "/v1/recertifications/due?withinDays=365"));
        Assert.Equal(["pharmacy_user/claims-recert/claims_lookup"], due.GrantsAddedSinceLast);

        _clock.Advance(TimeSpan.FromDays(1));
        var record = await As(TestUsers.Approver).SendOkAsync<RecertificationResponse>(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/recertifications", new RecertificationRequest(RecertificationDecision.Renew, null));
        Assert.Equal(due.Grants, record.GrantsReviewed);
        var renewed = await As(TestUsers.Reader).SendOkAsync<AgentResponse>(HttpMethod.Get, $"/v1/agents/{agent.Id}");
        Assert.True(renewed.RecertificationDueAt > agent.RecertificationDueAt);

        var sponsor = await As(TestUsers.Reader).SendOkAsync<PersonResponse>(HttpMethod.Get, $"/v1/persons/{agent.SponsorId}");
        await As(TestUsers.IdentityAdmin).SendOkAsync<PersonResponse>(
            HttpMethod.Put, $"/v1/persons/{sponsor.Id}", new PersonRequest(sponsor.DisplayName, sponsor.Email, "idp", TestUsers.Reader.Subject));
        var mine = Assert.Single(await As(TestUsers.Reader).SendOkAsync<List<SponsoredAgentDto>>(HttpMethod.Get, "/v1/me/agents"));
        Assert.Equal((agent.Id, 1), (mine.Id, mine.ActiveGrants.Count));
        Assert.Equal(["phi"], mine.RegulatedCategories);
        Assert.Empty(await As(TestUsers.Editor).SendOkAsync<List<SponsoredAgentDto>>(HttpMethod.Get, "/v1/me/agents"));

        var bySponsor = await As(TestUsers.Approver with { Subject = TestUsers.Reader.Subject }).SendAsync(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/recertifications", new RecertificationRequest(RecertificationDecision.Renew, null));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bySponsor.StatusCode);
    }

    /// <summary>Ingested gateway events move the identity's last-seen time.</summary>
    [Fact]
    public async Task IngestedEvents_UpdateLastSeen()
    {
        var agent = await Scenario.ActiveAgentAsync("seen", "spn-seen");
        var at = _clock.GetUtcNow();

        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RegistryDbContext>();
            await InvocationAuditIngestor.StoreAsync(db, [new AuditEvent { Source = "mcp-gateway", EventType = AuditEventTypes.McpRequest, Decision = "allow", Timestamp = at, AgentId = agent.Id, AgentPrincipal = "spn-seen" }], CancellationToken.None);
        }

        var seen = await As(TestUsers.Reader).SendOkAsync<AgentResponse>(HttpMethod.Get, $"/v1/agents/{agent.Id}");
        Assert.Equal(at, Assert.Single(seen.Environments).LastSeenAt!.Value, TimeSpan.FromMilliseconds(1));
    }

    /// <summary>
    /// Runs a lifecycle sweep.
    /// </summary>
    private Task<LifecycleSweepReport> Sweep() => As(TestUsers.Admin).SendOkAsync<LifecycleSweepReport>(HttpMethod.Post, "/v1/lifecycle/sweeps");
}
