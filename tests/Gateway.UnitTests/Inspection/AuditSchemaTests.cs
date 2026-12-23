using Gateway.TestSupport;
using Platform.Audit;

namespace Gateway.UnitTests.Inspection;

/// <summary>
/// Audit schema contract (plan item 4.7): every field a shipped compliance profile requires exists in the shared audit
/// schema, so a profile cannot demand a field gateways cannot record.
/// </summary>
public sealed class AuditSchemaTests
{
    /// <summary>Required fields of every shipped profile are known schema fields.</summary>
    /// <param name="profile">Profile id.</param>
    [Theory]
    [InlineData("hipaa")]
    [InlineData("pci-dss")]
    [InlineData("glba")]
    [InlineData("sox")]
    [InlineData("gdpr")]
    [InlineData("nist-800-53")]
    public void ProfileRequiredFields_ExistInSchema(string profile)
    {
        var unknown = TestCompliance.For(profile).AuditRequiredFields.Where(f => !AuditFields.All.ContainsKey(f)).ToList();

        Assert.True(unknown.Count == 0, $"{profile} requires unknown audit fields: {string.Join(", ", unknown)}");
    }
}
