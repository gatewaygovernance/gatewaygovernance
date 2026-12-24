using Gateway.Core.Errors;
using Gateway.TestSupport;
using Platform.Identity;
using Platform.Identity.Providers;
using Platform.Identity.Providers.Types;

namespace Gateway.UnitTests.Identity;

/// <summary>
/// Provider types (3.1–3.5): issuer derivation, secure option validation, type resolution, and claim mappings applied
/// through the real validation path.
/// </summary>
public sealed class ProviderTypeTests
{
    /// <summary>Symmetric or unsigned algorithms cannot be enabled for an IdP.</summary>
    /// <param name="algorithm">Algorithm.</param>
    [Theory]
    [InlineData("HS256")]
    [InlineData("none")]
    public void Options_RejectInsecureAlgorithms(string algorithm) =>
        Assert.Throws<InvalidOperationException>(Options(o => o.AllowedAlgorithms = [algorithm]).Validate);

    /// <summary>An IdP must declare audiences and roles, and skew is capped.</summary>
    [Fact]
    public void Options_RequireAudienceRoleAndBoundedSkew()
    {
        Assert.Throws<InvalidOperationException>(new IdentityProviderOptions { Id = "x", Issuer = "https://x" }.Validate);
        Assert.Throws<InvalidOperationException>(Options(o => o.ClockSkew = TimeSpan.FromMinutes(10)).Validate);
        Assert.Throws<InvalidOperationException>(Options(o => o.MaxMetadataAge = TimeSpan.FromMinutes(1)).Validate);
    }

    /// <summary>Required scopes may not be blank; scope claims default unless configured (token-scopes).</summary>
    [Fact]
    public void Options_ValidateScopes()
    {
        Assert.Throws<InvalidOperationException>(Options(o => o.RequiredScopes = [" "]).Validate);
        Options(o => o.RequiredScopes = []).Validate();
        Assert.Equal(IdentityProviderOptions.DefaultScopeClaims, Options(_ => { }).EffectiveScopeClaims);
        Assert.Equal(["custom"], Options(o => o.ScopeClaims = ["custom"]).EffectiveScopeClaims);
    }

    /// <summary>Issuers are derived per provider type.</summary>
    [Fact]
    public void Types_DeriveIssuers()
    {
        Assert.Equal("https://login.microsoftonline.com/t1/v2.0", new EntraProviderType().ResolveIssuer(new IdentityProviderOptions { Id = "e", TenantId = "t1" }));
        Assert.Equal("https://kc/realms/r1", new KeycloakProviderType().ResolveIssuer(new IdentityProviderOptions { Id = "k", BaseUrl = "https://kc/", Realm = "r1" }));
        Assert.Throws<InvalidOperationException>(() => new GenericOidcProviderType().ResolveIssuer(new IdentityProviderOptions { Id = "o" }));
    }

    /// <summary>ADFS bridges OIDC and SAML: both issuers are trusted, derived from the base URL.</summary>
    [Fact]
    public void ActiveDirectory_TrustsOidcAndSamlIssuers()
    {
        var registry = new ProviderHarness().Build(ProviderHarness.One("adfs", "Subject", new Dictionary<string, string?> { ["BaseUrl"] = "https://adfs.corp.test" }));
        var provider = Assert.Single(registry.Providers);

        Assert.Equal(["http://adfs.corp.test/adfs/services/trust", "https://adfs.corp.test/adfs"], provider.Issuers);
        Assert.Equal(new HashSet<TokenFormat> { TokenFormat.Jwt, TokenFormat.Saml2 }, provider.Formats);
    }

    /// <summary>Unknown types, and duplicate type names from plugins, fail startup.</summary>
    [Fact]
    public void TypeRegistry_RejectsUnknownAndDuplicateNames()
    {
        var registry = new IdentityProviderTypeRegistry(IdentityProviderTypeRegistry.BuiltIn);
        Assert.Same(registry.Resolve("oidc"), registry.Resolve("GENERIC-OIDC"));
        Assert.Throws<InvalidOperationException>(() => registry.Resolve("kerberos"));
        Assert.Throws<InvalidOperationException>(() => new IdentityProviderTypeRegistry([.. IdentityProviderTypeRegistry.BuiltIn, new KeycloakProviderType()]));
    }

    /// <summary>Duplicate provider ids fail startup.</summary>
    [Fact]
    public void Factory_RejectsDuplicateIds()
    {
        var settings = ProviderHarness.One("oidc", "Subject", new Dictionary<string, string?> { ["Issuer"] = "https://a.test" });
        foreach (var (key, value) in settings.ToList()) settings[key.Replace(":0:", ":1:")] = value;

        Assert.Throws<InvalidOperationException>(() => new ProviderHarness().Build(settings));
    }

    /// <summary>Claim mappings choose the principal and persona; persona values are translated; unknown ones are refused.</summary>
    [Fact]
    public async Task ClaimMappings_TranslatePersonaAndRejectUnknown()
    {
        var harness = new ProviderHarness();
        var issuer = new TestIssuer("https://partner.test");
        issuer.Publish(harness.Metadata);
        var registry = harness.Build(ProviderHarness.One("generic-oidc", "Subject", new Dictionary<string, string?>
        {
            ["Issuer"] = issuer.Issuer,
            ["ClaimMappings:principal"] = "email",
            ["ClaimMappings:personaType"] = "custom:persona",
            ["PersonaValues:pharmacist"] = "pharmacy_user",
        }));

        var identity = await ProviderHarness.Subject(registry, issuer.Token("u1", claims: Claims(("email", "pat@partner.test"), ("custom:persona", "pharmacist"))));
        var unknown = await Assert.ThrowsAsync<IdentityRejection>(() =>
            ProviderHarness.Subject(registry, issuer.Token("u1", claims: Claims(("email", "pat@partner.test"), ("custom:persona", "admin")))));

        Assert.Equal("pat@partner.test", identity.Subject);
        Assert.Equal("pharmacy_user", identity.Persona);
        Assert.Equal(GatewayReasons.PersonaUnknown, unknown.Reason);
    }

    /// <summary>A mapped environment claim must match the gateway's environment.</summary>
    [Fact]
    public async Task EnvironmentClaim_MustMatchGatewayEnvironment()
    {
        var harness = new ProviderHarness();
        var issuer = new TestIssuer("https://env.test");
        issuer.Publish(harness.Metadata);
        var registry = harness.Build(ProviderHarness.One("oidc", "Subject", new Dictionary<string, string?>
        {
            ["Issuer"] = issuer.Issuer,
            ["ClaimMappings:environment"] = "env",
        }));

        await ProviderHarness.Subject(registry, issuer.Token("u1", claims: Claims(("env", "prod"))));
        var wrong = await Assert.ThrowsAsync<IdentityRejection>(() => ProviderHarness.Subject(registry, issuer.Token("u1", claims: Claims(("env", "dev")))));
        var missing = await Assert.ThrowsAsync<IdentityRejection>(() => ProviderHarness.Subject(registry, issuer.Token("u1")));

        Assert.Equal(GatewayReasons.EnvironmentMismatch, wrong.Reason);
        Assert.Equal(GatewayReasons.EnvironmentMismatch, missing.Reason);
    }

    /// <summary>JWT replay protection needs a token id; tokens without <c>jti</c> are refused when it is configured.</summary>
    [Fact]
    public async Task ReplayProtection_RequiresTokenId()
    {
        var harness = new ProviderHarness();
        var issuer = new TestIssuer("https://jti.test");
        issuer.Publish(harness.Metadata);
        var registry = harness.Build(ProviderHarness.One("oidc", "Subject", new Dictionary<string, string?>
        {
            ["Issuer"] = issuer.Issuer,
            ["ReplayProtection"] = "BindToActor",
        }));

        var withId = await ProviderHarness.Subject(registry, issuer.Token("u1", claims: Claims(("jti", "t-1"))));
        await Assert.ThrowsAsync<IdentityRejection>(() => ProviderHarness.Subject(registry, issuer.Token("u1")));

        Assert.Equal(("t-1", ReplayProtection.BindToActor), (withId.TokenId, withId.Replay));
    }

    /// <summary>
    /// Valid baseline options with one change applied.
    /// </summary>
    private static IdentityProviderOptions Options(Action<IdentityProviderOptions> change)
    {
        var options = new IdentityProviderOptions { Id = "x", Issuer = "https://x", Audiences = ["a"], Roles = [TokenRole.Actor], RequiredScopes = ["s"] };
        change(options);
        return options;
    }

    /// <summary>
    /// Builds a claims dictionary.
    /// </summary>
    private static Dictionary<string, object> Claims(params (string Type, string Value)[] claims) => claims.ToDictionary(c => c.Type, object (c) => c.Value);
}
