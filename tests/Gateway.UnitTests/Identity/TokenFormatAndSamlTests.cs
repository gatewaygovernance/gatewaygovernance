using System.Text;
using Gateway.Core.Errors;
using Gateway.TestSupport;
using Platform.Identity;

namespace Gateway.UnitTests.Identity;

/// <summary>
/// Token format detection and SAML 2.0 validation (3.4): hardened XML parsing, metadata-based trust, signature key use,
/// audience and lifetime.
/// </summary>
public sealed class TokenFormatAndSamlTests
{
    private const string EntityId = "https://saas.test/idp";
    private const string MetadataUrl = "https://saas.test/metadata.xml";

    /// <summary>JWTs and SAML assertions (raw or base64) are told apart and their issuers read.</summary>
    [Fact]
    public void Read_DetectsFormatAndIssuer()
    {
        var saml = new TestSamlIssuer(EntityId, MetadataUrl).Assertion("u1");
        var rawSaml = Encoding.UTF8.GetString(Convert.FromBase64String(saml));

        Assert.Equal(new UnvalidatedToken(TokenFormat.Jwt, "https://a.test"), UnvalidatedToken.Read(new TestIssuer("https://a.test").Token("x")));
        Assert.Equal(new UnvalidatedToken(TokenFormat.Saml2, EntityId), UnvalidatedToken.Read(saml));
        Assert.Equal(new UnvalidatedToken(TokenFormat.Saml2, EntityId), UnvalidatedToken.Read(rawSaml));
    }

    /// <summary>DTDs (XXE), encrypted JWTs, garbage and oversized tokens are malformed.</summary>
    /// <param name="kind">Case.</param>
    [Theory]
    [InlineData("xxe")]
    [InlineData("jwe")]
    [InlineData("garbage")]
    [InlineData("oversized")]
    [InlineData("not-assertion")]
    public void Read_RejectsMalformed(string kind)
    {
        var token = kind switch
        {
            "xxe" => """<!DOCTYPE a [<!ENTITY x SYSTEM "file:///etc/passwd">]><Assertion xmlns="urn:oasis:names:tc:SAML:2.0:assertion"><Issuer>&x;</Issuer></Assertion>""",
            "jwe" => "a.b.c.d.e",
            "garbage" => "%%%not-a-token%%%",
            "oversized" => new string('a', UnvalidatedToken.MaxTokenLength + 1),
            _ => "<Response xmlns=\"urn:oasis:names:tc:SAML:2.0:protocol\"/>",
        };

        var rejection = Assert.Throws<IdentityRejection>(() => UnvalidatedToken.Read(token));
        Assert.Equal(GatewayReasons.TokenInvalid, rejection.Reason);
    }

    /// <summary>A signed assertion validates: NameID principal, attribute persona, assertion id, actor binding by default.</summary>
    [Fact]
    public async Task Saml_ValidAssertion_IsAccepted()
    {
        var (registry, issuer) = Build();

        var identity = await ProviderHarness.Subject(registry, issuer.Assertion("member-7", attributes: new Dictionary<string, string> { ["persona"] = "pharmacy_user" }));

        Assert.Equal(("member-7", "pharmacy_user", EntityId), (identity.Subject, identity.Persona, identity.Issuer));
        Assert.NotNull(identity.TokenId);
        Assert.Equal(ReplayProtection.BindToActor, identity.Replay);
    }

    /// <summary>A <c>OneTimeUse</c> condition makes the assertion single-use.</summary>
    [Fact]
    public async Task Saml_OneTimeUse_IsSingleUse()
    {
        var (registry, issuer) = Build();

        var identity = await ProviderHarness.Subject(registry, issuer.Assertion("member-7", oneTimeUse: true));

        Assert.Equal(ReplayProtection.SingleUse, identity.Replay);
    }

    /// <summary>Wrong audience, expired, signed with the encryption-only key, or tampered: rejected.</summary>
    /// <param name="kind">Case.</param>
    [Theory]
    [InlineData("audience")]
    [InlineData("expired")]
    [InlineData("encryption-key")]
    [InlineData("tampered")]
    public async Task Saml_InvalidAssertions_AreRejected(string kind)
    {
        var (registry, issuer) = Build();
        var token = kind switch
        {
            "audience" => issuer.Assertion("member-7", audience: "urn:other"),
            "expired" => issuer.Assertion("member-7", lifetime: TimeSpan.FromMinutes(-10)),
            "encryption-key" => issuer.Assertion("member-7", signWithEncryptionKey: true),
            _ => Convert.ToBase64String(Encoding.UTF8.GetBytes(
                Encoding.UTF8.GetString(Convert.FromBase64String(issuer.Assertion("member-7"))).Replace("member-7", "member-8"))),
        };

        var rejection = await Assert.ThrowsAsync<IdentityRejection>(() => ProviderHarness.Subject(registry, token));

        Assert.Equal(GatewayReasons.TokenInvalid, rejection.Reason);
    }

    /// <summary>Metadata that names a different entity id is not trusted.</summary>
    [Fact]
    public async Task Saml_MetadataEntityMismatch_FailsClosed()
    {
        var harness = new ProviderHarness();
        new TestSamlIssuer("https://imposter.test/idp", MetadataUrl).Publish(harness.Metadata);
        var registry = harness.Build(Settings());

        var rejection = await Assert.ThrowsAsync<IdentityRejection>(() =>
            ProviderHarness.Subject(registry, new TestSamlIssuer(EntityId, MetadataUrl).Assertion("member-7")));

        Assert.Equal(GatewayReasons.IssuerMetadataUnavailable, rejection.Reason);
    }

    /// <summary>
    /// Builds a SAML provider and its issuer.
    /// </summary>
    private static (Platform.Identity.Providers.IdentityProviderRegistry Registry, TestSamlIssuer Issuer) Build()
    {
        var harness = new ProviderHarness();
        var issuer = new TestSamlIssuer(EntityId, MetadataUrl);
        issuer.Publish(harness.Metadata);
        return (harness.Build(Settings()), issuer);
    }

    /// <summary>
    /// Settings for the SAML provider.
    /// </summary>
    private static Dictionary<string, string?> Settings() =>
        ProviderHarness.One("saml2", "Subject", new Dictionary<string, string?> { ["Issuer"] = EntityId, ["MetadataUrl"] = MetadataUrl });
}
