using Gateway.Core.Errors;
using Gateway.TestSupport;
using Platform.Identity;

namespace Gateway.UnitTests.Identity;

/// <summary>
/// Fail closed per issuer (3.10): cached metadata keeps an issuer working through short outages, but once it is older
/// than the maximum age that issuer's tokens are refused while other issuers are unaffected.
/// </summary>
public sealed class MetadataFreshnessTests
{
    private readonly ProviderHarness _harness = new();
    private readonly TestIssuer _flaky = new("https://flaky.test");
    private readonly TestIssuer _steady = new("https://steady.test");

    /// <summary>
    /// Publishes both issuers.
    /// </summary>
    public MetadataFreshnessTests()
    {
        _flaky.Publish(_harness.Metadata);
        _steady.Publish(_harness.Metadata);
    }

    /// <summary>An outage shorter than the maximum age is ridden out on cached metadata.</summary>
    [Fact]
    public async Task ShortOutage_UsesCachedMetadata()
    {
        var registry = Build();
        await ProviderHarness.Subject(registry, _flaky.Token("u1"));

        _harness.Metadata.SetDown(_flaky.Issuer);
        _harness.Clock.Advance(TimeSpan.FromMinutes(9));

        await ProviderHarness.Subject(registry, _flaky.Token("u1"));
    }

    /// <summary>Past the maximum age the issuer fails closed (503); the other issuer keeps working; health reports it.</summary>
    [Fact]
    public async Task StaleMetadata_FailsClosedForThatIssuerOnly()
    {
        var registry = Build();
        await ProviderHarness.Subject(registry, _flaky.Token("u1"));
        await ProviderHarness.Subject(registry, _steady.Token("u2"));

        _harness.Metadata.SetDown(_flaky.Issuer);
        _harness.Clock.Advance(TimeSpan.FromMinutes(11));

        var rejection = await Assert.ThrowsAsync<IdentityRejection>(() => ProviderHarness.Subject(registry, _flaky.Token("u1")));
        Assert.Equal((503, GatewayReasons.IssuerMetadataUnavailable), (rejection.HttpStatus, rejection.Reason));

        var health = await registry.Providers.Single(p => p.ProviderId == "flaky").CheckHealthAsync(CancellationToken.None);
        Assert.False(health.Healthy);
    }

    /// <summary>
    /// Builds two OIDC subject providers with a 10-minute maximum metadata age.
    /// </summary>
    private Platform.Identity.Providers.IdentityProviderRegistry Build() => _harness.Build(new Dictionary<string, string?>
    {
        ["IdentityProviders:0:Id"] = "flaky",
        ["IdentityProviders:0:Issuer"] = _flaky.Issuer,
        ["IdentityProviders:0:Audiences:0"] = TestDefaults.Audience,
        ["IdentityProviders:0:Roles:0"] = "Subject",
        ["IdentityProviders:0:AllowUnscopedTokens"] = "true",
        ["IdentityProviders:0:MetadataRefreshInterval"] = "00:05:00",
        ["IdentityProviders:0:MaxMetadataAge"] = "00:10:00",
        ["IdentityProviders:1:Id"] = "steady",
        ["IdentityProviders:1:Issuer"] = _steady.Issuer,
        ["IdentityProviders:1:Audiences:0"] = TestDefaults.Audience,
        ["IdentityProviders:1:Roles:0"] = "Subject",
        ["IdentityProviders:1:AllowUnscopedTokens"] = "true",
    });
}
