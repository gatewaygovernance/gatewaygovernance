namespace Registry.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Locates shipped configuration files so tests use the same profiles and sample imports as deployments.
/// </summary>
public static class RepositoryPaths
{
    /// <summary>Repository root (directory containing <c>McpGateway.slnx</c>).</summary>
    public static string Root { get; } = FindRoot();

    /// <summary>Compliance profile directory.</summary>
    public static string ComplianceProfiles => Path.Combine(Root, "config", "compliance-profiles");

    /// <summary>
    /// Reads a file under <c>config/agents</c>.
    /// </summary>
    /// <param name="fileName">File name, e.g. <c>sample-agents.yaml</c>.</param>
    /// <returns>The file contents.</returns>
    public static string ReadAgentsFile(string fileName) => File.ReadAllText(Path.Combine(Root, "config", "agents", fileName));

    /// <summary>
    /// Walks up from the test binaries to the solution directory.
    /// </summary>
    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "McpGateway.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root (McpGateway.slnx) not found.");
    }
}
