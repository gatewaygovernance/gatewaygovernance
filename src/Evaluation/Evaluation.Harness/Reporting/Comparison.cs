using System.Globalization;
using System.Text;
using Evaluation.Harness.Running;

namespace Evaluation.Harness.Reporting;

/// <summary>
/// Side-by-side comparison of runs on the same dataset (EV-F02, EV-F10): prompt versions, models or connectors, with
/// quality per dimension, latency and cost, so a choice is a measurement.
/// </summary>
public static class Comparison
{
    /// <summary>
    /// Renders a comparison as Markdown.
    /// </summary>
    /// <param name="runs">Runs (each labelled, e.g. by model or prompt version).</param>
    /// <returns>The report.</returns>
    /// <exception cref="InvalidOperationException">When the runs used different datasets, which makes them incomparable.</exception>
    public static string Render(IReadOnlyList<(string Label, RunResult Run)> runs)
    {
        if (runs.Select(r => r.Run.Links.DatasetSha256).Distinct(StringComparer.Ordinal).Count() > 1)
        {
            throw new InvalidOperationException("Runs on different datasets cannot be compared.");
        }

        var dimensions = runs.SelectMany(r => r.Run.Dimensions.Select(d => d.Dimension)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var report = new StringBuilder();
        report.AppendLine(CultureInfo.InvariantCulture, $"# Comparison on {runs[0].Run.Links.Dataset}");
        report.AppendLine();
        report.AppendLine("| Measure | " + string.Join(" | ", runs.Select(r => r.Label)) + " |");
        report.AppendLine("|---|" + string.Concat(runs.Select(_ => "---|")));
        Row(report, "Prompt", runs.Select(r => string.Join(", ", r.Run.Links.PromptVersions)));
        Row(report, "Model", runs.Select(r => string.Join(", ", r.Run.Links.Models)));
        Row(report, "Items passed", runs.Select(r => Percent(r.Run.PassRate)));
        foreach (var dimension in dimensions)
        {
            Row(report, dimension, runs.Select(r => r.Run.Dimensions.FirstOrDefault(d => d.Dimension == dimension) is { } d ? Percent(d.PassRate) : "-"));
        }

        Row(report, "Latency p50 (ms)", runs.Select(r => Percentile(r.Run, 0.5)));
        Row(report, "Latency p95 (ms)", runs.Select(r => Percentile(r.Run, 0.95)));
        Row(report, "Agent tokens", runs.Select(r => r.Run.Cost.AgentTokens.ToString(CultureInfo.InvariantCulture)));
        Row(report, "Judge tokens", runs.Select(r => r.Run.Cost.JudgeTokens.ToString(CultureInfo.InvariantCulture)));
        Row(report, "Token budget", runs.Select(r => r.Run.Cost.Budget is { } budget ? $"{r.Run.Cost.Total.ToString(CultureInfo.InvariantCulture)} of {budget.ToString(CultureInfo.InvariantCulture)}" : "-"));
        return report.ToString();
    }

    /// <summary>
    /// Appends a table row.
    /// </summary>
    private static void Row(StringBuilder report, string name, IEnumerable<string> values) =>
        report.AppendLine($"| {name} | " + string.Join(" | ", values) + " |");

    /// <summary>
    /// Formats a rate.
    /// </summary>
    private static string Percent(double rate) => (rate * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    /// <summary>
    /// A latency percentile of the items that ran.
    /// </summary>
    private static string Percentile(RunResult run, double percentile)
    {
        var latencies = run.Items.Where(i => i.Error is null).Select(i => i.LatencyMs).Order().ToList();
        if (latencies.Count == 0) return "-";
        return latencies[(int)Math.Clamp(Math.Ceiling(percentile * latencies.Count) - 1, 0, latencies.Count - 1)].ToString("0", CultureInfo.InvariantCulture);
    }
}
