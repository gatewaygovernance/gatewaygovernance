using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Platform.Messaging;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.AccessContracts;
using Registry.Contracts.BreakGlass;
using Platform.Policy;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// Emergency access end to end (HIPAA §164.312(a)(2)(ii)) and the registry mirror of gateway enforcement (agent-enforcement-levels).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class BreakGlassTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>An approved break-glass grant appears in the gateway policy (flagged, with expiry); revocation removes it; review closes it.</summary>
    [Fact]
    public async Task BreakGlass_FlowsToGatewayPolicy_AndRequiresReview()
    {
        var agent = await Scenario.ActiveAgentAsync("bg", "spn-bg");
        var server = await Scenario.ActiveServerAsync("claims-bg", agent.SponsorId);
        var gateway = As(TestUsers.Gateway);

        var requested = await As(TestUsers.Editor).SendOkAsync<BreakGlassResponse>(
            HttpMethod.Post,
            $"/v1/agents/{agent.Id}/break-glass",
            new BreakGlassRequest([new ContractGrantDto("pharmacy_user", server.Key, ScenarioBuilder.PhiTool, ["claims"], null)], "INC-77 pharmacy outage", 60));
        await As(TestUsers.Approver).SendOkAsync<BreakGlassResponse>(HttpMethod.Post, $"/v1/break-glass/{requested.Id}/approval");
        var active = await As(TestUsers.PrivacyApprover).SendOkAsync<BreakGlassResponse>(HttpMethod.Post, $"/v1/break-glass/{requested.Id}/approval");

        var withGrant = await gateway.SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-bg");
        await As(TestUsers.Approver).SendOkAsync<BreakGlassResponse>(HttpMethod.Post, $"/v1/break-glass/{requested.Id}/revoke", new RevokeRequest("INC-77 resolved"));
        var afterRevoke = await gateway.SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-bg");
        var pending = await As(TestUsers.Reader).SendOkAsync<List<BreakGlassResponse>>(HttpMethod.Get, "/v1/reports/break-glass-pending-review");
        await As(TestUsers.ComplianceReviewer).SendOkAsync<BreakGlassResponse>(HttpMethod.Post, $"/v1/break-glass/{requested.Id}/review", new BreakGlassReviewRequest("Access matched incident scope."));
        var pendingAfterReview = await As(TestUsers.Reader).SendOkAsync<List<BreakGlassResponse>>(HttpMethod.Get, "/v1/reports/break-glass-pending-review");

        Assert.True(active.IsActive);
        var grant = Assert.Single(withGrant.Grants);
        Assert.True(grant.BreakGlass);
        Assert.NotNull(grant.ExpiresAt);
        Assert.Empty(afterRevoke.Grants);
        Assert.Single(pending);
        Assert.Empty(pendingAfterReview);
    }

    /// <summary>Gateway enforcement changes are mirrored into the registry's audited store, idempotently.</summary>
    [Fact]
    public async Task EnforcementChanges_AreMirrored()
    {
        var transport = Factory.Services.GetRequiredService<IIntegrationEventTransport>();
        var agentId = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(new { agentId, level = "denied", reason = "INC-9", setBy = "admin-1", setAt = DateTimeOffset.UtcNow, expiresAt = (DateTimeOffset?)null });
        var message = new IntegrationEvent(Guid.NewGuid(), IntegrationTopics.EnforcementChanged, "EnforcementChanged", DateTimeOffset.UtcNow, payload);

        await Task.Delay(200);
        await transport.PublishAsync(message, CancellationToken.None);
        await transport.PublishAsync(message, CancellationToken.None);

        List<EnforcementRecordDto> records = [];
        for (var i = 0; i < 50 && records.Count == 0; i++)
        {
            await Task.Delay(100);
            records = await As(TestUsers.Reader).SendOkAsync<List<EnforcementRecordDto>>(HttpMethod.Get, $"/v1/enforcement-records?agentId={agentId}");
        }

        var record = Assert.Single(records);
        Assert.Equal("denied", record.Level);
        Assert.Equal("admin-1", record.SetBy);
    }
}
