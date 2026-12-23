using System.Collections.Concurrent;
using Platform.Policy;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Compliance;

namespace Gateway.TestSupport;

/// <summary>
/// Compliance settings composed from the shipped profile YAML exactly as the registry composes them, so gateway tests
/// run against real detector packs, modes and finding mappings.
/// </summary>
public static class TestCompliance
{
    private static readonly ConcurrentDictionary<string, ComplianceSettingsDto> Cache = new(StringComparer.Ordinal);

    /// <summary>The healthcare profile set (<c>hipaa</c>).</summary>
    public static ComplianceSettingsDto Health => For("hipaa");

    /// <summary>The financial-services profile set (<c>pci-dss</c> + <c>glba</c>).</summary>
    public static ComplianceSettingsDto Finance => For("pci-dss", "glba");

    /// <summary>
    /// Composes settings for a profile set.
    /// </summary>
    /// <param name="profileIds">Profile ids (file names under <c>config/compliance-profiles</c>).</param>
    /// <returns>The settings.</returns>
    public static ComplianceSettingsDto For(params string[] profileIds) =>
        Cache.GetOrAdd(string.Join('+', profileIds), _ => ComplianceComposer
            .Compose(ComplianceProfileLoader.LoadActive(RepositoryPaths.Resolve("config", "compliance-profiles"), profileIds))
            .ToGatewaySettings());
}
