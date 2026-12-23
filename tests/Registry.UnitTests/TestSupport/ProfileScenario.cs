namespace Registry.UnitTests.TestSupport;

/// <summary>
/// One regulatory configuration under which the same lifecycle tests run, proving the domain is industry-agnostic.
/// Scenarios are passed to theories as serializable keys of the form <c>profile+profile:category:agreement</c>.
/// </summary>
/// <param name="ProfileIds">Active profiles.</param>
/// <param name="Category">A regulated category defined by those profiles.</param>
/// <param name="RequiredAgreement">The agreement type that category requires of vendors.</param>
public sealed record ProfileScenario(string[] ProfileIds, string Category, string RequiredAgreement)
{
    /// <summary>
    /// Healthcare and finance scenario keys used as xUnit theory data.
    /// </summary>
    public static TheoryData<string> Keys => new()
    {
        "hipaa:phi:baa",
        "pci-dss+glba:cardholder:pci-aoc",
        "pci-dss+glba:npi:glba-service-provider",
    };

    /// <summary>
    /// Parses a scenario key.
    /// </summary>
    /// <param name="key">Key such as <c>hipaa:phi:baa</c>.</param>
    /// <returns>The scenario.</returns>
    public static ProfileScenario Parse(string key)
    {
        var parts = key.Split(':');
        return new ProfileScenario(parts[0].Split('+'), parts[1], parts[2]);
    }
}
