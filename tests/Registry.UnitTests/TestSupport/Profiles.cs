using Registry.Domain.Compliance;
using Registry.Infrastructure.Compliance;

namespace Registry.UnitTests.TestSupport;

/// <summary>
/// Loads the real, shipped compliance profiles from <c>config/compliance-profiles</c> so tests exercise the same
/// configuration that production uses.
/// </summary>
public static class Profiles
{
    /// <summary>Absolute path of the shipped profile directory.</summary>
    public static string Directory { get; } = Path.Combine(FindRepositoryRoot(), "config", "compliance-profiles");

    /// <summary>
    /// Loads and composes the given profiles.
    /// </summary>
    /// <param name="ids">Profile ids, e.g. <c>"hipaa"</c>.</param>
    /// <returns>The composed context.</returns>
    public static ComplianceContext Compose(params string[] ids) =>
        ComplianceComposer.Compose(ComplianceProfileLoader.LoadActive(Directory, ids));

    /// <summary>
    /// Loads one profile without composing it.
    /// </summary>
    /// <param name="id">Profile id.</param>
    /// <returns>The parsed profile.</returns>
    public static ComplianceProfile Load(string id) => ComplianceProfileLoader.LoadFile(Path.Combine(Directory, $"{id}.yaml"));

    /// <summary>
    /// Walks up from the test binaries to the directory containing the solution file.
    /// </summary>
    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "McpGateway.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root (McpGateway.slnx) not found.");
    }
}
