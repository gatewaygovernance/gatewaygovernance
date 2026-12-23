using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Platform.Messaging;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.AccessContracts;
using Registry.Contracts.Agents;
using Platform.Policy;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// The gateway-facing effective-policy API (MG-I01, RG-02): grants only for active agents with enforceable contracts,
/// ETag revalidation, and gateway-only access.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class GatewayPolicyTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>An active agent with an approved contract receives its grants and the pinned server entry.</summary>
    [Fact]
    public async Task ActiveAgent_WithApprovedContract_ReceivesGrants()
    {
        var (agent, contract) = await SetupAsync("ok", "spn-ok");

        var policy = await As(TestUsers.Gateway).SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-ok");

        Assert.Equal(agent.Id, policy.AgentId);
        Assert.Equal("prod", policy.Environment);
        Assert.Equal(contract.Version, policy.ContractVersion);
        var grant = Assert.Single(policy.Grants);
        Assert.Equal(ScenarioBuilder.PhiTool, grant.ToolName);
        var server = Assert.Single(policy.Servers);
        Assert.Equal("token-exchange", server.CredentialForwarding);
        Assert.True(Assert.Single(server.Tools).Attested);
        var persona = Assert.Single(policy.Personas!);
        Assert.Equal((grant.Persona, 2), (persona.Id, persona.MinimumAal));
    }

    /// <summary>
    /// The same agent's staging identity receives no grant over regulated data (nonprod-data): its policy names the staging
    /// environment and carries neither the PHI grant nor the server, while the production identity keeps both.
    /// </summary>
    [Fact]
    public async Task NonProdIdentity_ReceivesNoRegulatedGrants()
    {
        var agent = await Scenario.ActiveAgentAsync("env", "spn-env-prod", "spn-env-staging");
        var server = await Scenario.ActiveServerAsync("claims-env", agent.SponsorId);
        await Scenario.ApprovedContractAsync(agent.Id, server.Key);
        var gateway = As(TestUsers.Gateway);

        var staging = await gateway.SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-env-staging");
        var prod = await gateway.SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-env-prod");

        Assert.Equal(("staging", 0, 0), (staging.Environment, staging.Grants.Count, staging.Servers.Count));
        Assert.Equal(("prod", 1, 1), (prod.Environment, prod.Grants.Count, prod.Servers.Count));
    }

    /// <summary>The contract's migration shadow period reaches the gateway with the policy (plan item 7.2).</summary>
    [Fact]
    public async Task ShadowPeriod_IsPublishedToGateway()
    {
        var agent = await Scenario.ActiveAgentAsync("shd", "spn-shd");
        var server = await Scenario.ActiveServerAsync("claims-shd", agent.SponsorId);
        var until = DateTimeOffset.UtcNow.AddDays(7);
        await Scenario.ApprovedContractAsync(agent.Id, server.Key, until);

        var policy = await As(TestUsers.Gateway).SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-shd");

        Assert.Equal(until, policy.ShadowUntil!.Value, TimeSpan.FromMilliseconds(1));
    }

    /// <summary>A gateway's manifest-mismatch report withdraws the tool from every effective policy (rug pull, C7).</summary>
    [Fact]
    public async Task ManifestMismatchReport_WithdrawsTool()
    {
        await SetupAsync("rug", "spn-rug");
        var gateway = As(TestUsers.Gateway);
        var before = await gateway.SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-rug");
        var tool = Assert.Single(Assert.Single(before.Servers).Tools);
        var payload = JsonSerializer.Serialize(new { serverKey = before.Servers[0].Key, toolName = tool.Name, pinnedHash = tool.ManifestHash, advertisedHash = new string('f', 64) });

        await Factory.Services.GetRequiredService<IIntegrationEventTransport>().PublishAsync(
            new IntegrationEvent(Guid.NewGuid(), IntegrationTopics.ToolManifestMismatch, "ToolManifestMismatch", DateTimeOffset.UtcNow, payload), CancellationToken.None);

        EffectivePolicyDto after = before;
        for (var i = 0; i < 50 && after.Servers.Count > 0 && after.Servers[0].Tools[0].Attested; i++)
        {
            await Task.Delay(100);
            after = await gateway.SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-rug");
        }

        Assert.False(Assert.Single(Assert.Single(after.Servers).Tools).Attested);
    }

    /// <summary>Unchanged policies revalidate with 304 Not Modified.</summary>
    [Fact]
    public async Task Policy_SupportsETagRevalidation()
    {
        await SetupAsync("etag", "spn-etag");
        var gateway = As(TestUsers.Gateway).Client;

        var first = await gateway.GetAsync("/v1/gateway/policies/spn-etag");
        var request = new HttpRequestMessage(HttpMethod.Get, "/v1/gateway/policies/spn-etag");
        request.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        var second = await gateway.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
    }

    /// <summary>Revoking the contract removes every grant (default deny).</summary>
    [Fact]
    public async Task RevokedContract_YieldsNoGrants()
    {
        var (_, contract) = await SetupAsync("rev", "spn-rev");
        await As(TestUsers.Approver).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{contract.Id}/revoke", new RevokeRequest("incident"));

        var policy = await As(TestUsers.Gateway).SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-rev");

        Assert.Null(policy.ContractId);
        Assert.Empty(policy.Grants);
    }

    /// <summary>A suspended agent receives no grants even with an approved contract.</summary>
    [Fact]
    public async Task SuspendedAgent_YieldsNoGrants()
    {
        var (agent, _) = await SetupAsync("sus", "spn-sus");
        await As(TestUsers.Approver).SendOkAsync<AgentResponse>(HttpMethod.Post, $"/v1/agents/{agent.Id}/transitions", new TransitionRequest(LifecycleState.Suspended, "rate breach"));

        var policy = await As(TestUsers.Gateway).SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-sus");

        Assert.Equal("suspended", policy.LifecycleState);
        Assert.Empty(policy.Grants);
    }

    /// <summary>The agent's escalation routes reach the gateway, so sponsor alerts carry the route for their severity.</summary>
    [Fact]
    public async Task EscalationRoutes_ReachThePolicy()
    {
        await Scenario.ActiveAgentAsync("esc", "spn-esc", escalation: [new EscalationRouteDto("critical", "claims-oncall", "pager:claims", 15)]);

        var policy = await As(TestUsers.Gateway).SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-esc");

        Assert.Equal(new PolicyEscalationRouteDto("critical", "claims-oncall", "pager:claims", 15), Assert.Single(policy.Escalation!));
    }

    /// <summary>Unknown principals are 404 (the gateway denies); non-gateway callers are 403.</summary>
    [Fact]
    public async Task UnknownPrincipal_And_NonGatewayCaller_AreRejected()
    {
        var unknown = await As(TestUsers.Gateway).SendAsync(HttpMethod.Get, "/v1/gateway/policies/spn-nobody");
        var reader = await As(TestUsers.Reader).SendAsync(HttpMethod.Get, "/v1/gateway/policies/spn-nobody");

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, reader.StatusCode);
    }

    /// <summary>
    /// Creates an active agent with the given principal, an active PHI server and an approved contract.
    /// </summary>
    private async Task<(AgentResponse Agent, AccessContractResponse Contract)> SetupAsync(string suffix, string principal)
    {
        var agent = await Scenario.ActiveAgentAsync(suffix, principal);
        var server = await Scenario.ActiveServerAsync($"claims-{suffix}", agent.SponsorId);
        var contract = await Scenario.ApprovedContractAsync(agent.Id, server.Key);
        return (agent, contract);
    }
}
