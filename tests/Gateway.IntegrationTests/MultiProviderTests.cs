using System.Net;
using System.Text.Json.Nodes;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;

namespace Gateway.IntegrationTests;

/// <summary>
/// Several identity providers in one gateway (plan item 3.8): Entra-type agents with Keycloak-type, generic OIDC and SAML
/// humans all validate; tokens are only accepted from the provider and role they belong to.
/// </summary>
public sealed class MultiProviderTests : GatewayTestBase
{
    private const string EntraAudience = "api://mcp-gateway";
    private readonly TestIssuer _entra = new("https://login.microsoftonline.com/tenant-1/v2.0", TestDefaults.AgentClaims);
    private readonly TestIssuer _keycloak = new("https://kc.test/realms/members");
    private readonly TestIssuer _partner = new("https://partner.okta.test/oauth2/default");

    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["IdentityProviders:3:Id"] = "entra-corporate",
        ["IdentityProviders:3:Type"] = "entra",
        ["IdentityProviders:3:TenantId"] = "tenant-1",
        ["IdentityProviders:3:Audiences:0"] = EntraAudience,
        ["IdentityProviders:3:Roles:0"] = "Actor",
        ["IdentityProviders:3:RequiredScopes:0"] = TestDefaults.AgentScope,
        ["IdentityProviders:4:Id"] = "keycloak-members",
        ["IdentityProviders:4:Type"] = "keycloak",
        ["IdentityProviders:4:BaseUrl"] = "https://kc.test",
        ["IdentityProviders:4:Realm"] = "members",
        ["IdentityProviders:4:Audiences:0"] = TestDefaults.Audience,
        ["IdentityProviders:4:Roles:0"] = "Subject",
        ["IdentityProviders:4:AllowUnscopedTokens"] = "true",
        ["IdentityProviders:5:Id"] = "partner-okta",
        ["IdentityProviders:5:Type"] = "generic-oidc",
        ["IdentityProviders:5:Issuer"] = _partner.Issuer,
        ["IdentityProviders:5:Audiences:0"] = TestDefaults.Audience,
        ["IdentityProviders:5:Roles:0"] = "Subject",
        ["IdentityProviders:5:AllowUnscopedTokens"] = "true",
        ["IdentityProviders:5:ClaimMappings:persona"] = "custom:persona",
        ["IdentityProviders:5:PersonaValues:pharmacist"] = TestPolicies.Persona,
    };

    /// <summary>An Entra agent can act for Keycloak, partner-OIDC and SAML humans in the same gateway.</summary>
    /// <param name="human">Human IdP.</param>
    [Theory]
    [InlineData("keycloak")]
    [InlineData("partner")]
    [InlineData("saml")]
    public async Task EntraAgent_WithEachHumanProvider_CanCallTools(string human)
    {
        PublishIssuers();
        Gateway.Policies.Set(EntraAgent());
        var subject = human switch
        {
            "keycloak" => _keycloak.Token("kc-user", claims: new Dictionary<string, object> { ["persona"] = TestPolicies.Persona }),
            "partner" => _partner.Token("okta-user", claims: new Dictionary<string, object> { ["custom:persona"] = "pharmacist" }),
            _ => Gateway.SamlIssuer.Assertion("saml-user", attributes: new Dictionary<string, string> { ["persona"] = TestPolicies.Persona }),
        };
        var client = new McpTestClient(Gateway.CreateClient(), EntraAgentToken(), subject);
        await client.InitializeAsync();

        var reply = await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C77" });

        Assert.Equal(HttpStatusCode.OK, reply.Status);
    }

    /// <summary>Cross-provider confusion is refused: an Entra (actor-only) token as the human, or a Keycloak token minted for Entra's audience.</summary>
    /// <param name="kind">Case.</param>
    /// <param name="reason">Expected reason.</param>
    [Theory]
    [InlineData("entra-as-subject", "issuer_not_trusted")]
    [InlineData("keycloak-entra-audience", "token_invalid")]
    public async Task CrossProviderTokens_AreRejected(string kind, string reason)
    {
        PublishIssuers();
        var subject = kind == "entra-as-subject"
            ? _entra.Token("entra-user", audience: EntraAudience, claims: new Dictionary<string, object> { ["oid"] = "entra-user" })
            : _keycloak.Token("kc-user", audience: EntraAudience);

        var reply = await new McpTestClient(Gateway.CreateClient(), EntraAgentToken(), subject).InitializeAsync();

        Assert.Equal((HttpStatusCode.Unauthorized, reason), (reply.Status, reply.Reason));
    }

    /// <summary>
    /// A second provider trusted for agents cannot take over a registered agent by minting a token with its principal
    /// (ADR-0012): the policy names the provider that vouches for the principal.
    /// </summary>
    [Fact]
    public async Task OtherActorProvider_WithARegisteredPrincipal_IsRefused()
    {
        PublishIssuers();
        Gateway.Policies.Set(EntraAgent());

        var reply = await Gateway.Agent("entra-object-id-1").InitializeAsync();

        Assert.Equal((HttpStatusCode.Forbidden, "agent_not_registered"), (reply.Status, reply.Reason));
    }

    /// <summary>With two providers trusted for agents, a policy that records no provider binds to neither.</summary>
    [Fact]
    public async Task PolicyWithoutProvider_WithTwoActorProviders_IsRefused()
    {
        PublishIssuers();
        Gateway.Policies.Set(TestPolicies.ClaimsAgent("entra-object-id-1"));

        var reply = await new McpTestClient(Gateway.CreateClient(), EntraAgentToken(), Gateway.SubjectToken()).InitializeAsync();

        Assert.Equal((HttpStatusCode.Forbidden, "agent_not_registered"), (reply.Status, reply.Reason));
    }

    /// <summary>An unmapped partner persona is refused at the identity layer.</summary>
    [Fact]
    public async Task PartnerPersona_NotMapped_IsRejected()
    {
        PublishIssuers();
        var subject = _partner.Token("okta-user", claims: new Dictionary<string, object> { ["custom:persona"] = "superuser" });

        var reply = await new McpTestClient(Gateway.CreateClient(), EntraAgentToken(), subject).InitializeAsync();

        Assert.Equal((HttpStatusCode.Forbidden, "persona_unknown"), (reply.Status, reply.Reason));
    }

    /// <summary>
    /// Serves the extra issuers' metadata.
    /// </summary>
    private void PublishIssuers()
    {
        _entra.Publish(Gateway.IdpMetadata);
        _keycloak.Publish(Gateway.IdpMetadata);
        _partner.Publish(Gateway.IdpMetadata);
    }

    /// <summary>
    /// The Entra agent's policy, vouched for by the Entra provider.
    /// </summary>
    private static Platform.Policy.EffectivePolicyDto EntraAgent() =>
        TestPolicies.ClaimsAgent("entra-object-id-1") with { IdentityProvider = "entra-corporate" };

    /// <summary>
    /// An Entra managed-identity token: the principal is the <c>oid</c> claim.
    /// </summary>
    private string EntraAgentToken() =>
        _entra.Token("ignored-sub", audience: EntraAudience, claims: new Dictionary<string, object> { ["oid"] = "entra-object-id-1" });
}
