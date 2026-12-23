using System.Net;
using Platform.Policy;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.AccessContracts;
using Registry.Contracts.Agents;
using Registry.Contracts.Personas;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// ADR-0012 slice 1 through the API: profile personas are seeded as records to review, personas are configuration
/// (pipeline only), grants are checked against persona records, and suspending one environment's identity reaches the
/// gateway policy.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class PersonasAndIdentitiesTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>The HIPAA profile's personas exist as records flagged for review, and still usable.</summary>
    [Fact]
    public async Task ProfilePersonas_AreSeededForReview()
    {
        var personas = await As(TestUsers.Reader).SendOkAsync<List<PersonaResponse>>(HttpMethod.Get, "/v1/personas?needsReview=true");

        var pharmacy = Assert.Single(personas, p => p.Id == "pharmacy_user");
        Assert.True(pharmacy.Usable);
        Assert.Equal(["phi"], pharmacy.RegulatedCategories);
    }

    /// <summary>The pipeline defines personas; an editor may not while pipeline-only-config is enforced.</summary>
    [Fact]
    public async Task Personas_AreConfiguration()
    {
        var request = new PersonaRequest("Pharmacy staff", "internal", "entra-corporate", new AssuranceDto(2, 2, 2), ["phi"], null, null, "live");

        Assert.Equal(HttpStatusCode.Forbidden, (await As(TestUsers.Editor).SendAsync(HttpMethod.Put, "/v1/personas/pharmacy_user", request)).StatusCode);
        var updated = await As(TestUsers.Pipeline).SendOkAsync<PersonaResponse>(HttpMethod.Put, "/v1/personas/pharmacy_user", request);

        Assert.Equal((false, 2), (updated.NeedsReview, updated.Assurance!.Aal));
    }

    /// <summary>A contract may not target a reserved persona.</summary>
    [Fact]
    public async Task ReservedPersona_CannotBeGranted()
    {
        var agent = await Scenario.ActiveAgentAsync("reserved", "spn-reserved");
        var server = await Scenario.ActiveServerAsync("claims-reserved", agent.SponsorId);
        await As(TestUsers.Pipeline).SendOkAsync<PersonaResponse>(
            HttpMethod.Put, "/v1/personas/pharmacy_user", new PersonaRequest("Pharmacy staff", "internal", null, null, ["phi"], null, null, "reserved"));

        var draft = await As(TestUsers.Pipeline).SendAsync(HttpMethod.Post, $"/v1/agents/{agent.Id}/contracts", ScenarioBuilder.Terms(server.Key));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, draft.StatusCode);
        Assert.Contains("persona.not_usable", await draft.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>Suspending the production identity removes its grants and tells the gateway the identity is suspended.</summary>
    [Fact]
    public async Task SuspendedIdentity_ReachesGatewayPolicy()
    {
        var agent = await Scenario.ActiveAgentAsync("suspend", "spn-suspend");
        var server = await Scenario.ActiveServerAsync("claims-suspend", agent.SponsorId);
        await Scenario.ApprovedContractAsync(agent.Id, server.Key);

        Assert.Equal(HttpStatusCode.Forbidden, (await As(TestUsers.Editor).SendAsync(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/identities/prod/state", new IdentityStateRequest(IdentityState.Suspended, "investigation"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As(TestUsers.Admin).SendAsync(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/identities/prod/state", new IdentityStateRequest(IdentityState.Suspended, "investigation"))).StatusCode);
        var updated = await As(TestUsers.IdentityAdmin).SendOkAsync<AgentResponse>(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/identities/prod/state", new IdentityStateRequest(IdentityState.Suspended, "investigation"));
        var policy = await As(TestUsers.Gateway).SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-suspend");

        Assert.Equal(IdentityState.Suspended, Assert.Single(updated.Environments).State);
        Assert.Equal("suspended", policy.IdentityState);
        Assert.Empty(policy.Grants);
    }
}
