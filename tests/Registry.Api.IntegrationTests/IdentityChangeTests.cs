using System.Net;
using Npgsql;
using Platform.Policy;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.Agents;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// Security audit 2026-11, finding 1 and 2 through the API: an editor cannot bind a new principal to a live agent (which
/// would receive its effective policy) or swap its sponsor through <c>PUT /v1/agents/{id}</c>; identity administrators
/// change identities on their own path, and an identity they add to a live agent starts suspended.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class IdentityChangeTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>Editors are refused; the identity administrator's addition gets no grants until resumed.</summary>
    [Fact]
    public async Task LiveAgentIdentities_ChangeOnlyThroughIdentityAdmin()
    {
        var agent = await Scenario.ActiveAgentAsync("rebind", "spn-rebind");
        var server = await Scenario.ActiveServerAsync("claims-rebind", agent.SponsorId);
        await Scenario.ApprovedContractAsync(agent.Id, server.Key);
        var request = ToRequest(agent);
        var prod = request.Environments[0];
        var other = await Scenario.PersonAsync("other-sponsor@example.test");

        foreach (var (change, code) in new[]
                 {
                     (request with { Environments = [prod, new AgentEnvironmentDto(EnvironmentType.Staging, "spn-attacker")] }, "agent.identity_change_requires_identity_admin"),
                     (request with { Environments = [prod with { IdentityPrincipalId = "spn-attacker" }] }, "agent.identity_change_requires_identity_admin"),
                     (request with { SponsorId = other.Id }, "agent.sponsor_immutable"),
                 })
        {
            var refused = await As(TestUsers.Editor).SendAsync(HttpMethod.Put, $"/v1/agents/{agent.Id}", change);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Contains(code, await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await As(TestUsers.Gateway).SendAsync(HttpMethod.Get, "/v1/gateway/policies/spn-attacker")).StatusCode);
        var identities = new IdentitiesRequest([prod, new AgentEnvironmentDto(EnvironmentType.Staging, "spn-rebind-staging")], "staging rollout");
        Assert.Equal(HttpStatusCode.Forbidden, (await As(TestUsers.Editor).SendAsync(HttpMethod.Put, $"/v1/agents/{agent.Id}/identities", identities)).StatusCode);

        var updated = await As(TestUsers.IdentityAdmin).SendOkAsync<AgentResponse>(HttpMethod.Put, $"/v1/agents/{agent.Id}/identities", identities);

        Assert.Equal(IdentityState.Suspended, updated.Environments.Single(e => e.IdentityPrincipalId == "spn-rebind-staging").State);
        var policy = await As(TestUsers.Gateway).SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-rebind-staging");
        Assert.Equal("suspended", policy.IdentityState);
        Assert.Empty(policy.Grants);
    }

    /// <summary>
    /// Finding 5: a principal belongs to one agent. Registration refuses a taken principal, the database refuses one
    /// written around the API, and should two agents still list it (data from before the trigger) the policy lookup
    /// fails closed.
    /// </summary>
    [Fact]
    public async Task Principal_BelongsToOneAgent()
    {
        var agent = await Scenario.ActiveAgentAsync("unique", "spn-unique");
        var editor = As(TestUsers.Editor);
        var copy = RegistryApiDriver.AgentRequestFor("agent-copy", agent.SponsorId, agent.BusinessThemeId, agent.ModelsUsed[0].VendorId, "phi", 1, "spn-unique");

        var refused = await editor.SendAsync(HttpMethod.Post, "/v1/agents", copy);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("agent.principal_taken", await refused.ViolationCodesAsync());

        var other = await editor.RegisterAgentAsync(copy with { Environments = [new AgentEnvironmentDto(EnvironmentType.Prod, "spn-other")] });
        var steal = """UPDATE agents SET "Environments" = jsonb_set("Environments", '{0,IdentityPrincipalId}', '"spn-unique"') WHERE "Id" = '""" + other.Id + "'";
        Assert.Equal(PostgresErrorCodes.UniqueViolation, (await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(steal))).SqlState);

        await ExecuteAsync("ALTER TABLE agents DISABLE TRIGGER agents_guard_principals");
        await ExecuteAsync(steal);
        await ExecuteAsync("ALTER TABLE agents ENABLE TRIGGER agents_guard_principals");
        Assert.Equal(HttpStatusCode.NotFound, (await As(TestUsers.Gateway).SendAsync(HttpMethod.Get, "/v1/gateway/policies/spn-unique")).StatusCode);
    }

    /// <summary>
    /// Builds an update request that repeats an agent's current registration.
    /// </summary>
    private static AgentRequest ToRequest(AgentResponse agent) => new(
        agent.ExternalKey, agent.Name, agent.SponsorId, agent.OperatorId, agent.ReviewerId, agent.Class, agent.RiskTier, agent.SensitiveDataCategories,
        agent.BusinessThemeId, agent.CreatedVia, agent.RegistrationCommit, agent.Environments, agent.ModelsUsed, agent.Connectors, agent.Purpose, agent.Audience,
        agent.Escalation, agent.Runtime);
}
