namespace Gateway.TestSupport;

/// <summary>
/// Locates files in the repository (shipped configuration, realm exports) from a test's output directory.
/// </summary>
public static class RepositoryPaths
{
    /// <summary>
    /// Resolves a path below the repository root (the nearest ancestor holding the solution file).
    /// </summary>
    /// <param name="parts">Path segments below the root.</param>
    /// <returns>The absolute path.</returns>
    public static string Resolve(params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "McpGateway.slnx"))) root = root.Parent;
        return Path.Combine([root?.FullName ?? throw new DirectoryNotFoundException("Repository root not found."), .. parts]);
    }
}
