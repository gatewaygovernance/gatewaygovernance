using System.Text.Json;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Audit;

/// <summary>
/// The audit archive's write-once retention (plan item 4.9) must cover the strictest active profile: the deployed
/// parameter is checked against the composed retention so a profile change cannot silently outgrow the storage policy.
/// </summary>
public sealed class AuditInfrastructureTests
{
    /// <summary>The production parameter file's retention covers its declared profile set, and storage is immutable.</summary>
    [Fact]
    public void ArchiveRetention_CoversActiveProfiles()
    {
        var root = Path.GetFullPath(Path.Combine(Profiles.Directory, "..", ".."));
        using var parameters = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "deploy", "azure", "audit", "main.parameters.json")));
        var profiles = parameters.RootElement.GetProperty("metadata").GetProperty("activeComplianceProfiles").EnumerateArray().Select(p => p.GetString()!).ToArray();
        var retentionYears = parameters.RootElement.GetProperty("parameters").GetProperty("retentionYears").GetProperty("value").GetInt32();

        var composed = Profiles.Compose(profiles).Retention;

        Assert.True(retentionYears >= composed.MinimumYears, $"Archive retention {retentionYears}y is below the {composed.MinimumYears}y required by {string.Join('+', profiles)}.");
        Assert.True(composed.Immutable);
        Assert.Contains("immutabilityPeriodSinceCreationInDays: retentionDays", File.ReadAllText(Path.Combine(root, "deploy", "azure", "audit", "main.bicep")), StringComparison.Ordinal);
    }
}
