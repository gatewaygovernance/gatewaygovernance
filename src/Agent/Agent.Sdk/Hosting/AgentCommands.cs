using System.Reflection;
using Agent.Sdk.Conformance;
using Microsoft.AspNetCore.Builder;

namespace Agent.Sdk.Hosting;

/// <summary>
/// Pipeline commands an agent answers instead of serving: <c>--check-conformance</c> runs the release-gate scan
/// (AR-F03, AR-G01).
/// </summary>
public static class AgentCommands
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
        if (!args.Contains("--check-conformance", StringComparer.Ordinal)) return false;

        _ = app;
        var violations = AgentConformance.Check(Assembly.GetEntryAssembly()!);
        foreach (var violation in violations) output.WriteLine(violation);
        if (violations.Count == 0) output.WriteLine("The agent conforms to the scaffold.");
        exitCode = violations.Count == 0 ? 0 : 1;
        return true;
    }
}
