using Gateway.Core.Errors;
using Gateway.TestSupport;
using Platform.Identity;

namespace Gateway.UnitTests.Identity;

/// <summary>
/// ID-05: a token issued for longer than its issuer may grant is refused (one hour by default); an issuer configured
/// for a longer mechanism (managed identity) accepts up to its maximum; the maximum itself is bounded.
/// </summary>
public sealed class TokenLifetimeTests
{
    private const string Issuer = "https://lifetime.test";
    private const string EntityId = "https://saml-lifetime.test/idp";
    private const string MetadataUrl = "https://saml-lifetime.test/metadata.xml";

    /// <summary>JWTs: within the hour is accepted, beyond it refused; a longer configured maximum applies.</summary>
    [Fact]
    public async Task Jwt_LifetimeIsBoundedPerIssuer()
    {
        var harness = new ProviderHarness();
        var issuer = new TestIssuer(Issuer);
        issuer.Publish(harness.Metadata);
        var strict = harness.Build(ProviderHarness.One("oidc", "Subject", new Dictionary<string, string?> { ["Issuer"] = Issuer }));
        var managed = harness.Build(ProviderHarness.One("oidc", "Subject", new Dictionary<string, string?> { ["Issuer"] = Issuer, ["MaxTokenLifetime"] = "1.00:00:00" }));

        await ProviderHarness.Subject(strict, issuer.Token("member-1", lifetime: TimeSpan.FromMinutes(55)));
        var refused = await Assert.ThrowsAsync<IdentityRejection>(() => ProviderHarness.Subject(strict, issuer.Token("member-1", lifetime: TimeSpan.FromHours(2))));
        Assert.Equal(GatewayReasons.TokenInvalid, refused.Reason);
        Assert.Contains("lifetime", refused.Message, StringComparison.Ordinal);

        await ProviderHarness.Subject(managed, issuer.Token("agent-1", lifetime: TimeSpan.FromHours(20)));
        await Assert.ThrowsAsync<IdentityRejection>(() => ProviderHarness.Subject(managed, issuer.Token("agent-1", lifetime: TimeSpan.FromHours(30))));
    }

    /// <summary>SAML assertions are held to the same maximum.</summary>
    [Fact]
    public async Task Saml_LifetimeIsBounded()
    {
        var harness = new ProviderHarness();
        var issuer = new TestSamlIssuer(EntityId, MetadataUrl);
        issuer.Publish(harness.Metadata);
        var registry = harness.Build(ProviderHarness.One("saml2", "Subject", new Dictionary<string, string?> { ["Issuer"] = EntityId, ["MetadataUrl"] = MetadataUrl }));

        await ProviderHarness.Subject(registry, issuer.Assertion("member-2", lifetime: TimeSpan.FromMinutes(30)));
        await Assert.ThrowsAsync<IdentityRejection>(() => ProviderHarness.Subject(registry, issuer.Assertion("member-2", lifetime: TimeSpan.FromHours(3))));
    }

    /// <summary>The maximum is between five minutes and 24 hours.</summary>
    [Fact]
    public void Options_BoundTheMaximum()
    {
        IdentityProviderOptions With(TimeSpan max) => new() { Id = "x", Issuer = "https://x", Audiences = ["a"], Roles = [TokenRole.Subject], MaxTokenLifetime = max };

        Assert.Equal(TimeSpan.FromHours(1), new IdentityProviderOptions().MaxTokenLifetime);
        With(TimeSpan.FromHours(24)).Validate();
        Assert.Throws<InvalidOperationException>(With(TimeSpan.FromHours(25)).Validate);
        Assert.Throws<InvalidOperationException>(With(TimeSpan.FromMinutes(1)).Validate);
    }
}
