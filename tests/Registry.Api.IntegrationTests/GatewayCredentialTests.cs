using System.Net;
using Platform.Policy;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.Agents;
using Registry.Contracts.Audit;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// ADR-0016 slice 3 through the API: identity administrators issue keys bound to an identity, the key is shown once,
/// gateways introspect it, and revocation, identity suspension and retirement all make it inactive.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class GatewayCredentialTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>Issue, introspect, revoke.</summary>
    [Fact]
    public async Task Key_IsBoundIntrospectedAndRevocable()
    {
        var agent = await Scenario.ActiveAgentAsync("keys", "spn-keys");
        var path = $"/v1/agents/{agent.Id}/identities/prod/credentials";

        Assert.Equal(HttpStatusCode.Forbidden, (await As(TestUsers.Admin).SendAsync(HttpMethod.Post, path, new CredentialIssueRequest(null))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await As(TestUsers.IdentityAdmin).SendAsync(HttpMethod.Post, path, new CredentialIssueRequest(365))).StatusCode);
        var issued = await As(TestUsers.IdentityAdmin).SendOkAsync<IssuedCredentialResponse>(HttpMethod.Post, path, new CredentialIssueRequest(7));

        Assert.StartsWith("mcpk_", issued.Key, StringComparison.Ordinal);
        Assert.Equal(issued.Key[^4..], issued.Credential.Last4);
        var active = await Introspect(issued.Key);
        Assert.Equal((true, "spn-keys", "prod"), (active.Active, active.PrincipalId, active.Environment));
        Assert.False((await Introspect(issued.Key + "x")).Active);
        Assert.DoesNotContain(issued.Key, await (await As(TestUsers.Reader).SendAsync(HttpMethod.Get, path)).Content.ReadAsStringAsync(), StringComparison.Ordinal);

        await As(TestUsers.IdentityAdmin).SendOkAsync<GatewayCredentialDto>(HttpMethod.Post, $"{path}/{issued.Credential.Id}/revocation", new CredentialRevocationRequest("rotated"));
        Assert.Equal(CredentialIntrospection.Inactive, await Introspect(issued.Key));

        // AU-01: the refused issuance is an identity event too.
        var trail = await As(TestUsers.Admin).SendOkAsync<List<AuditEventDto>>(HttpMethod.Get, $"/v1/audit?entityType=AgentLifecycle&entityId={agent.Id}");
        Assert.Contains(trail, e => e.Action == "credential.issue_failed");
        Assert.Contains(trail, e => e.Action == "credential.issued");
    }

    /// <summary>A suspended identity's key is inactive; retirement revokes every key.</summary>
    [Fact]
    public async Task Key_FollowsIdentityAndRetirement()
    {
        var agent = await Scenario.ActiveAgentAsync("keys2", "spn-keys2");
        var path = $"/v1/agents/{agent.Id}/identities/prod/credentials";
        var key = (await As(TestUsers.IdentityAdmin).SendOkAsync<IssuedCredentialResponse>(HttpMethod.Post, path, new CredentialIssueRequest(null))).Key;

        await As(TestUsers.IdentityAdmin).SendOkAsync<AgentResponse>(HttpMethod.Post, $"/v1/agents/{agent.Id}/identities/prod/state", new IdentityStateRequest(IdentityState.Suspended, "incident"));
        Assert.False((await Introspect(key)).Active);
        await As(TestUsers.IdentityAdmin).SendOkAsync<AgentResponse>(HttpMethod.Post, $"/v1/agents/{agent.Id}/identities/prod/state", new IdentityStateRequest(IdentityState.Active, "cleared"));
        Assert.True((await Introspect(key)).Active);

        await As(TestUsers.Admin).SendOkAsync<RetirementResponse>(HttpMethod.Post, $"/v1/agents/{agent.Id}/retirement", new RetirementRequest("decommissioned"));
        var keys = await As(TestUsers.Reader).SendOkAsync<List<GatewayCredentialDto>>(HttpMethod.Get, path);
        Assert.NotNull(Assert.Single(keys).RevokedAt);
        Assert.False((await Introspect(key)).Active);
    }

    /// <summary>
    /// Introspects a key as the gateway.
    /// </summary>
    private Task<CredentialIntrospection> Introspect(string key) =>
        As(TestUsers.Gateway).SendOkAsync<CredentialIntrospection>(HttpMethod.Post, "/v1/gateway/credentials/introspection", new CredentialIntrospectionRequest(key));
}
