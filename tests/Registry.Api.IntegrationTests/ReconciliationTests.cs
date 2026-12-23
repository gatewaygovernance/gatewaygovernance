using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.Audit;
using Platform.Policy;
using Registry.Infrastructure.Reconciliation;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// Reconciliation end to end (plan item 6.10, RG-I03): the run reads the registry plus (faked) Entra, Azure Resource Graph and gateway APIs,
/// reports seeded drift, records the run in the chained trail and is readable by reviewers only.
/// </summary>
/// <param name="postgres">PostgreSQL fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class ReconciliationTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    private static readonly Guid UnknownAgent = Guid.NewGuid();

    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> ConfigurationOverrides => new Dictionary<string, string?>
    {
        ["Reconciliation:Gateways:0:Name"] = "mcp-gateway",
        ["Reconciliation:CheckResources"] = "true",
        ["Reconciliation:Gateways:0:AdminBaseUrl"] = "http://mcp-gateway-admin.test:8081",
        ["Reconciliation:Gateways:0:Scope"] = "api://mcp-gateway-admin/.default",
    };

    /// <inheritdoc />
    protected override void ConfigureTestServices(IServiceCollection services)
    {
        services.RemoveAll<IDirectoryPrincipalSource>();
        services.AddSingleton<IDirectoryPrincipalSource>(new FakeDirectory());
        services.RemoveAll<IGatewayStateSource>();
        services.AddSingleton<IGatewayStateSource>(new FakeGateway());
        services.RemoveAll<IResourceIdentitySource>();
        services.AddSingleton<IResourceIdentitySource>(new FakeResources());
    }

    /// <summary>Seeded drift is reported, recorded and restricted.</summary>
    [Fact]
    public async Task Run_ReportsSeededDrift()
    {
        await Scenario.ActiveAgentAsync("recon", "sp-registered");

        var report = await As(TestUsers.Admin).SendOkAsync<ReconciliationReport>(HttpMethod.Post, "/v1/reconciliation/runs");
        var latest = await As(TestUsers.ComplianceReviewer).SendOkAsync<ReconciliationReport>(HttpMethod.Get, "/v1/reconciliation/latest");
        var denied = await As(TestUsers.Reader).SendAsync(HttpMethod.Get, "/v1/reconciliation/latest");
        var trail = await As(TestUsers.Admin).SendOkAsync<List<AuditEventDto>>(HttpMethod.Get, "/v1/audit?entityType=ReconciliationRun");

        Assert.Contains(report.Drifts, d => d.Kind == "unregistered-principal" && d.Subject == "sp-shadow");
        Assert.Contains(report.Drifts, d => d.Kind == "enforcement-unknown-agent" && d.Subject == $"mcp-gateway/{UnknownAgent}");
        Assert.Contains(report.Drifts, d => d.Kind == "identity-outside-boundary" && d.Subject == "id-agent-shadow");
        Assert.Contains(report.Drifts, d => d.Kind == "unregistered-identity" && d.Subject == "id-agent-shadow");
        Assert.DoesNotContain(report.Drifts, d => d.Subject == "agent-recon");
        Assert.Equal(["directory", "resources", "mcp-gateway"], report.Sources);
        Assert.Equal(report.RunId, latest.RunId);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(report.RunId.ToString(), Assert.Single(trail).EntityId);
    }

    /// <summary>
    /// HI-03: a principal retagged to another environment outside governance has its identity suspended, which the
    /// gateway policy then reflects.
    /// </summary>
    [Fact]
    public async Task ContradictingTags_SuspendTheIdentity()
    {
        var agent = await Scenario.ActiveAgentAsync("recon-moved", "sp-moved");

        var report = await As(TestUsers.Admin).SendOkAsync<ReconciliationReport>(HttpMethod.Post, "/v1/reconciliation/runs");
        var policy = await As(TestUsers.Gateway).SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/sp-moved");

        var drift = Assert.Single(report.Drifts, d => d.Kind == "boundary-mismatch");
        Assert.Equal((agent.Id, "prod", ReconciliationControls.Suspended), (drift.AgentId, drift.Environment, drift.Action));
        Assert.Contains(report.Drifts, d => d.Kind == "untagged-principal" && d.AgentId == agent.Id);
        Assert.Equal("suspended", policy.IdentityState);
    }

    /// <summary>Directory events need the webhook role and are refused while scheduled reconciliation is off.</summary>
    [Fact]
    public async Task DirectoryEvents_NeedTheRole_AndScheduledReconciliation()
    {
        var events = new DirectoryEventsRequest([new DirectoryEventDto("Add service principal", "sp-new", null)]);

        var reader = await As(TestUsers.Reader).SendAsync(HttpMethod.Post, "/v1/reconciliation/directory-events", events);
        var pipeline = await As(TestUsers.Pipeline).SendAsync(HttpMethod.Post, "/v1/reconciliation/directory-events", events);

        Assert.Equal(HttpStatusCode.Forbidden, reader.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, pipeline.StatusCode);
    }

    /// <summary>
    /// Entra with the registered principal and one shadow agent.
    /// </summary>
    private sealed class FakeDirectory : IDirectoryPrincipalSource
    {
        /// <inheritdoc />
        public Task<IReadOnlyList<DirectoryPrincipal>> ListAgentPrincipalsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DirectoryPrincipal>>(
            [
                new("sp-registered", "app-1", "Registered", true),
                new("sp-shadow", "app-2", "Shadow", true),
                new("sp-moved", "app-3", "Moved to dev", true, ["mcp-environment:dev"]),
            ]);
    }

    /// <summary>
    /// Azure with one hand-crafted agent identity outside the boundary.
    /// </summary>
    private sealed class FakeResources : IResourceIdentitySource
    {
        /// <inheritdoc />
        public Task<IReadOnlyList<ResourceIdentity>> ListAgentIdentitiesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ResourceIdentity>>(
            [
                new("/subscriptions/s/resourceGroups/rg-team-sandbox/providers/Microsoft.ManagedIdentity/userAssignedIdentities/id-agent-shadow",
                    "id-agent-shadow", "rg-team-sandbox", "oid-shadow", new Dictionary<string, string> { ["mcp-class"] = "application" }),
            ]);
    }

    /// <summary>
    /// A gateway enforcing an action for an agent the registry does not know.
    /// </summary>
    private sealed class FakeGateway : IGatewayStateSource
    {
        /// <inheritdoc />
        public Task<IReadOnlyList<EnforcementEntry>> ListAsync(GatewayEndpoint gateway, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<EnforcementEntry>>([new(gateway.Name, UnknownAgent, "denied", null)]);
    }
}
