using Registry.Domain.Compliance;
using Registry.Infrastructure.Compliance;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Compliance;

/// <summary>
/// Verifies the shipped profile files parse and validate, and that retention conflicts are detected at load time.
/// </summary>
public sealed class ProfileLoadingTests
{
    /// <summary>Every shipped profile file must be internally valid.</summary>
    [Theory]
    [InlineData("hipaa")]
    [InlineData("pci-dss")]
    [InlineData("glba")]
    [InlineData("sox")]
    [InlineData("gdpr")]
    [InlineData("nist-800-53")]
    public void ShippedProfile_IsValid(string id)
    {
        var profile = Profiles.Load(id);

        Assert.Equal(id, profile.Id);
        Assert.Empty(ProfileValidator.Validate(profile));
    }

    /// <summary>
    /// The government starter profile blocks <c>government-id</c> findings by data class and leaves classification
    /// markings unmapped, so a classified marking is always a leak.
    /// </summary>
    [Fact]
    public void GovernmentProfile_MapsGovernmentIdFindings()
    {
        var context = Profiles.Compose("nist-800-53");
        var rule = context.DetectorRules["government-id"];

        Assert.Equal(InspectionMode.Block, rule.Mode);
        Assert.Equal(new[] { "identity-document" }, rule.Findings["passport-number"]);
        Assert.Equal(new[] { "taxpayer-id" }, rule.Findings["ein"]);
        Assert.Equal(new[] { "controlled-unclassified" }, rule.Findings["control-marking"]);
        Assert.False(rule.Findings.ContainsKey("classification-marking"));
        Assert.True(context.IsRegulated("cui"));
        Assert.Equal(3, context.Retention.MinimumYears);
    }

    /// <summary>A profile written with former control ids loads with the current keys; the strictest floor wins.</summary>
    [Fact]
    public void FormerControlIds_AreReplaced()
    {
        var path = Path.GetTempFileName();
        var shipped = File.ReadAllText(Path.Combine(Profiles.Directory, "nist-800-53.yaml"));
        File.WriteAllText(path, shipped.Replace("floors: { contract-authorization: enforce, rate-limits: enforce", "floors: { MG-02: enforce, rate-limits: audit, PL-03: enforce", StringComparison.Ordinal)
            .Replace("  call-audit: [", "  MG-07: [", StringComparison.Ordinal));

        var profile = ComplianceProfileLoader.LoadFile(path);
        File.Delete(path);

        Assert.Empty(ProfileValidator.Validate(profile));
        Assert.Equal(Profiles.Load("nist-800-53").TierControls!.Select(t => t.Floors), profile.TierControls!.Select(t => t.Floors));
        Assert.Contains("call-audit", profile.ControlCitations.Keys);
        Assert.DoesNotContain("MG-07", profile.ControlCitations.Keys);
    }

    /// <summary>A profile that is configured but has no file fails startup.</summary>
    [Fact]
    public void MissingProfile_FailsToLoad()
    {
        var exception = Assert.Throws<ComplianceProfileException>(() => Profiles.Compose("does-not-exist"));
        Assert.Contains(exception.Errors, e => e.Contains("does-not-exist"));
    }

    /// <summary>GDPR's retention maximum is below HIPAA's minimum; without an approved override composition fails.</summary>
    [Fact]
    public void HipaaWithGdpr_WithoutOverride_ReportsRetentionConflict()
    {
        var exception = Assert.Throws<ComplianceProfileException>(() => Profiles.Compose("hipaa", "gdpr"));
        Assert.Contains(exception.Errors, e => e.Contains("Retention conflict"));
    }

    /// <summary>An approved override resolves the conflict and is recorded on the effective retention.</summary>
    [Fact]
    public void HipaaWithGdpr_WithOverride_UsesOverride()
    {
        var profiles = ComplianceProfileLoader.LoadActive(Profiles.Directory, ["hipaa", "gdpr"]);

        var context = ComplianceComposer.Compose(profiles, new RetentionOverride(6, "LEGAL-1234"));

        Assert.Equal(6, context.Retention.MinimumYears);
        Assert.Equal("LEGAL-1234", context.Retention.OverrideApprovalReference);
    }

    /// <summary>An override configured where no conflict exists is rejected so stale overrides are noticed.</summary>
    [Fact]
    public void Override_WithoutConflict_IsRejected()
    {
        var profiles = ComplianceProfileLoader.LoadActive(Profiles.Directory, ["hipaa"]);

        var exception = Assert.Throws<ComplianceProfileException>(() => ComplianceComposer.Compose(profiles, new RetentionOverride(6, "LEGAL-1")));
        Assert.Contains(exception.Errors, e => e.Contains("override"));
    }

    /// <summary>Regulated profiles forbid capturing model content; gateways receive it in the compliance settings (ADR-0017 decision 8).</summary>
    [Fact]
    public void RegulatedProfiles_ForbidContentCapture()
    {
        Assert.True(Profiles.Compose("hipaa").ToGatewaySettings().ContentCaptureForbidden);
        Assert.False(Profiles.Compose("gdpr").ToGatewaySettings().ContentCaptureForbidden);

        var invalid = ComplianceProfileLoader.LoadActive(Profiles.Directory, ["gdpr"])[0] with { ContentCapture = "sometimes" };
        Assert.Contains(ProfileValidator.Validate(invalid), e => e.Contains("contentCapture", StringComparison.Ordinal));
    }
}
