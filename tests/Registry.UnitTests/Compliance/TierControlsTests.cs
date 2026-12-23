using Registry.Domain.Compliance;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Compliance;

/// <summary>
/// ADR-0012 slice 3: per-tier control floors are validated so a higher tier is never looser, and compose across
/// profiles and lower tiers strictest-wins.
/// </summary>
public sealed class TierControlsTests
{
    /// <summary>A higher tier that drops or lowers a floor is rejected; bad ids and modes are reported.</summary>
    [Fact]
    public void LooserHigherTier_IsRejected()
    {
        var errors = new List<string>();

        TierControls.Validate(
            [Tier(3, ("contract-authorization", "enforce"), ("result-inspection", "audit")), Tier(4, ("contract-authorization", "audit")), Tier(4, ("bad", "off"))],
            errors);

        Assert.Contains(errors, e => e.Contains("Tier 4 has tier controls more than once", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Tier 4 is looser than tier 3 for contract-authorization", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Tier 4 is looser than tier 3 for result-inspection", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("'bad', which is not a known control", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("a floor is audit or enforce", StringComparison.Ordinal));
    }

    /// <summary>A higher tier may not drop write approval or allow longer sessions; limits must be in range.</summary>
    [Fact]
    public void LooserRequirementsAtHigherTier_AreRejected()
    {
        var errors = new List<string>();

        TierControls.Validate(
            [Tier(2) with { RequireHumanApprovalForWrites = true, MaxSessionMinutes = 30 }, Tier(3) with { MaxSessionMinutes = 60 }, Tier(4) with { RequireHumanApprovalForWrites = true, MaxSessionMinutes = 2 }],
            errors);

        Assert.Contains(errors, e => e.Contains("Tier 3 drops requireHumanApprovalForWrites", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Tier 3 allows longer sessions than tier 2", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Tier 4 maxSessionMinutes is 2", StringComparison.Ordinal));
    }

    /// <summary>Requirements compose like floors: approval if any profile requires it at or below the tier, the shortest limit.</summary>
    [Fact]
    public void Requirements_ComposeAcrossProfilesAndTiers()
    {
        var a = Profiles.Load("hipaa") with { TierControls = [Tier(3) with { RequireHumanApprovalForWrites = true }] };
        var b = Profiles.Load("sox") with { TierControls = [Tier(2) with { MaxSessionMinutes = 60 }, Tier(4) with { MaxSessionMinutes = 15 }] };

        var compliance = ComplianceComposer.Compose([a, b]);

        Assert.Equal(TierRequirements.None, compliance.RequirementsForTier(1));
        Assert.Equal(new TierRequirements(false, 60), compliance.RequirementsForTier(2));
        Assert.Equal(new TierRequirements(true, 60), compliance.RequirementsForTier(3));
        Assert.Equal(new TierRequirements(true, 15), compliance.RequirementsForTier(4));
    }

    /// <summary>Floors compose strictest-wins across profiles and carry up to every higher tier.</summary>
    [Fact]
    public void Floors_ComposeAcrossProfilesAndTiers()
    {
        var a = Profiles.Load("hipaa") with { TierControls = [Tier(2, ("result-inspection", "audit"))] };
        var b = Profiles.Load("sox") with { TierControls = [Tier(3, ("result-inspection", "enforce"), ("contract-authorization", "enforce"))] };

        var compliance = ComplianceComposer.Compose([a, b]);

        Assert.Empty(compliance.FloorsForTier(1));
        Assert.Equal(new Dictionary<string, string> { ["result-inspection"] = "audit" }, compliance.FloorsForTier(2));
        Assert.Equal(new Dictionary<string, string> { ["result-inspection"] = "enforce", ["contract-authorization"] = "enforce" }, compliance.FloorsForTier(4));
    }

    /// <summary>The shipped profiles' tier controls are valid.</summary>
    /// <param name="profile">Profile id.</param>
    [Theory]
    [InlineData("hipaa")]
    [InlineData("pci-dss")]
    [InlineData("glba")]
    [InlineData("nist-800-53")]
    public void ShippedTierControls_AreValid(string profile)
    {
        var loaded = Profiles.Load(profile);

        Assert.Empty(ProfileValidator.Validate(loaded));
        Assert.Equal("enforce", ComplianceComposer.Compose([loaded]).FloorsForTier(4)["nonprod-data"]);
    }

    /// <summary>
    /// Builds a tier's floors.
    /// </summary>
    private static TierControls Tier(int tier, params (string Control, string Mode)[] floors) =>
        new(tier, floors.ToDictionary(f => f.Control, f => f.Mode));
}
