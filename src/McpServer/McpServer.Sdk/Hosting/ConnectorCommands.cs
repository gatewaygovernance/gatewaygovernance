using System.Reflection;
using McpServer.Sdk.Conformance;
using McpServer.Sdk.Governance;
using McpServer.Sdk.Manifest;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace McpServer.Sdk.Hosting;

/// <summary>
/// Pipeline commands a connector answers instead of serving: <c>--write-manifest &lt;path&gt;</c> regenerates the
/// registration, <c>--check-manifest &lt;path&gt;</c> fails when the committed one differs from the code (MS-08), and
/// <c>--check-conformance</c> runs the release-gate scan (MS-F10).
/// </summary>
public static class ConnectorCommands
{
    /// <summary>
    /// Runs a command when one was requested.
    /// </summary>
    /// <param name="app">Built application (not started).</param>
    /// <param name="args">Command-line arguments.</param>
    /// <param name="output">Where results are written.</param>
    /// <param name="exitCode">Process exit code when a command ran.</param>
    /// <returns><c>true</c> when a command ran and the process should exit.</returns>
    public static bool TryRun(WebApplication app, IReadOnlyList<string> args, TextWriter output, out int exitCode)
    {
        exitCode = 0;
        var command = args.FirstOrDefault(a => a is "--write-manifest" or "--check-manifest" or "--check-conformance");
        if (command is null) return false;

        var options = app.Services.GetRequiredService<IOptions<ConnectorOptions>>().Value;
        var catalog = app.Services.GetRequiredService<ToolCatalog>();
        var manifest = ServerManifest.Render(options, catalog, app.Services.GetRequiredService<ContextCatalog>());
        var path = args.SkipWhile(a => a != command).Skip(1).FirstOrDefault();
        switch (command)
        {
            case "--write-manifest" when path is not null:
                File.WriteAllText(path, manifest);
                output.WriteLine($"Wrote {path}.");
                return true;
            case "--check-manifest" when path is not null:
                var current = File.Exists(path) ? File.ReadAllText(path) : null;
                if (Normalize(current) == Normalize(manifest))
                {
                    output.WriteLine($"{path} matches the code.");
                    return true;
                }

                output.WriteLine($"{path} differs from the code; run --write-manifest and submit it for re-registration (MS-08).");
                exitCode = 1;
                return true;
            case "--check-conformance":
                var violations = ConnectorConformance.Check(Assembly.GetEntryAssembly()!, catalog);
                foreach (var violation in violations) output.WriteLine(violation);
                if (violations.Count == 0) output.WriteLine("The connector conforms to the scaffold.");
                exitCode = violations.Count == 0 ? 0 : 1;
                return true;
            default:
                output.WriteLine($"{command} needs a path.");
                exitCode = 2;
                return true;
        }
    }

    /// <summary>
    /// Normalizes line endings for comparison.
    /// </summary>
    private static string? Normalize(string? text) => text?.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();
}
