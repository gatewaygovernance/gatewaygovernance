using System.Net;
using Platform.Policy;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.Agents;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// One-call onboarding (ID-F01) through the API: identity administrators register an agent and receive its key in one
/// call; repeats are idempotent, never leave two live keys, and refuse a different sponsor.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class OnboardingTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>Onboard, repeat, rotate, conflict.</summary>
    [Fact]
    public async Task Onboarding_IsOneCallAndIdempotent()
    {
        var editor = As(TestUsers.Editor);
        var sponsor = await editor.CreatePersonAsync("sponsor-onboard@example.test");
        var other = await editor.CreatePersonAsync("other-onboard@example.test");
        var theme = await editor.CreateThemeAsync("Theme onboard");
        var vendor = await editor.CreateVendorAsync("Vendor onboard", "baa");
        var request = new OnboardRequest(RegistryApiDriver.AgentRequestFor("agent-onboard", sponsor.Id, theme.Id, vendor.Id, null, 3, "spn-onboard"), CredentialLifetimeDays: 7);

        Assert.Equal(HttpStatusCode.Forbidden, (await editor.SendAsync(HttpMethod.Post, "/v1/agents/onboard", request)).StatusCode);
        var first = await As(TestUsers.IdentityAdmin).SendOkAsync<OnboardResponse>(HttpMethod.Post, "/v1/agents/onboard", request);

        Assert.True(first.Created);
        Assert.Equal(LifecycleState.Draft, first.Agent.LifecycleState);
        Assert.Equal("spn-onboard", first.Credential!.Credential.PrincipalId);
        Assert.False((await Introspect(first.Credential.Key)).Active);

        var repeat = await As(TestUsers.IdentityAdmin).SendOkAsync<OnboardResponse>(HttpMethod.Post, "/v1/agents/onboard", request);
        Assert.Equal((false, first.Agent.Id, (IssuedCredentialResponse?)null), (repeat.Created, repeat.Agent.Id, repeat.Credential));

        await As(TestUsers.IdentityAdmin).SendOkAsync<GatewayCredentialDto>(
            HttpMethod.Post, $"/v1/agents/{first.Agent.Id}/identities/prod/credentials/{first.Credential.Credential.Id}/revocation", new CredentialRevocationRequest("lost"));
        var rotated = await As(TestUsers.IdentityAdmin).SendOkAsync<OnboardResponse>(HttpMethod.Post, "/v1/agents/onboard", request);
        Assert.NotEqual(first.Credential.Key, rotated.Credential!.Key);

        var conflict = await As(TestUsers.IdentityAdmin).SendAsync(
            HttpMethod.Post, "/v1/agents/onboard", request with { Agent = request.Agent with { SponsorId = other.Id } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, conflict.StatusCode);
        Assert.Contains("agent.onboard_conflict", await conflict.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Introspects a key as the gateway.
    /// </summary>
    private Task<CredentialIntrospection> Introspect(string key) =>
        As(TestUsers.Gateway).SendOkAsync<CredentialIntrospection>(HttpMethod.Post, "/v1/gateway/credentials/introspection", new CredentialIntrospectionRequest(key));
}
