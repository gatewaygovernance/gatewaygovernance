using Registry.Domain.Compliance;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Compliance;

/// <summary>
/// Verifies strictest-wins composition when several profiles are active.
/// </summary>
public sealed class CompositionTests
{
    /// <summary>HIPAA + PCI DSS: longest retention, union of detectors, union of tier roles, tightest break-glass.</summary>
    [Fact]
    public void HipaaPlusPci_AppliesStrictestRules()
    {
        var context = Profiles.Compose("hipaa", "pci-dss");

        Assert.Equal(6, context.Retention.MinimumYears);
        Assert.True(context.Retention.Immutable);
        Assert.Equal(InspectionMode.Block, context.Detectors["health-record"]);
        Assert.Equal(InspectionMode.Block, context.Detectors["payment-card"]);
        Assert.Equal(InspectionMode.Flag, context.Detectors["common-pii"]);

        var tier3 = context.ApprovalRequirementFor(3);
        Assert.Equal(new[] { "PrivacyOfficer", "Registry.Approver", "SecurityOfficer" }, tier3.RequiredRoles.Order());
        Assert.Equal(3, tier3.RequiredApprovals);

        Assert.Equal(120, context.BreakGlass!.MaxDurationMinutes);
        Assert.True(context.IsRegulated("phi"));
        Assert.True(context.IsRegulated("cardholder"));
    }

    /// <summary>Detector finding mappings are unioned per pack: a kind mapped by two profiles carries both classes.</summary>
    [Fact]
    public void DetectorFindings_AreUnionedAcrossProfiles()
    {
        var context = Profiles.Compose("hipaa", "glba");

        var commonPii = context.DetectorRules["common-pii"];

        Assert.Equal(InspectionMode.Flag, commonPii.Mode);
        Assert.Equal(new[] { "customer-contact", "demographics" }, commonPii.Findings["email"].Order());
        Assert.Equal(new[] { "clinical" }, context.DetectorRules["health-record"].Findings["diagnosis-code"]);
    }

    /// <summary>A finding mapped to a data class the profile does not define is a profile error.</summary>
    [Fact]
    public void DetectorFindings_MustUseDefinedDataClasses()
    {
        var profile = Profiles.Load("hipaa");
        var broken = profile with
        {
            Detectors = [new DetectorSetting("health-record", InspectionMode.Block, new Dictionary<string, string> { ["mrn"] = "no-such-class" })],
        };

        Assert.Contains(ProfileValidator.Validate(broken), e => e.Contains("no-such-class", StringComparison.Ordinal));
    }

    /// <summary>A category's required agreements follow the active profiles only.</summary>
    [Fact]
    public void RequiredAgreements_ComeFromActiveProfiles()
    {
        Assert.Equal(new[] { "baa" }, Profiles.Compose("hipaa").RequiredAgreementsFor(["phi"]));
        Assert.Equal(new[] { "glba-service-provider", "pci-aoc" }, Profiles.Compose("pci-dss", "glba").RequiredAgreementsFor(["cardholder", "npi"]));
        Assert.False(Profiles.Compose("pci-dss", "glba").IsKnownCategory("phi"));
    }

    /// <summary>Two profiles assigning the same data class to different categories cannot be combined.</summary>
    [Fact]
    public void ConflictingDataClassCategories_FailComposition()
    {
        var first = Profiles.Load("hipaa");
        var second = Profiles.Load("glba") with
        {
            DataClasses = [new DataClass("claims", "npi", SensitivityLevel.Restricted)],
            Detectors = [],
        };

        var exception = Assert.Throws<ComplianceProfileException>(() => ComplianceComposer.Compose([first, second]));
        Assert.Contains(exception.Errors, e => e.Contains("'claims'"));
    }

    /// <summary>Activating no profiles is an error, never an empty rule set.</summary>
    [Fact]
    public void NoProfiles_FailComposition() =>
        Assert.Throws<ComplianceProfileException>(() => ComplianceComposer.Compose([]));
}
