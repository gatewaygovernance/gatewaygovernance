using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Observability.Core.Health;

/// <summary>
/// Builds a report from a directory of scanner output named <c>&lt;kind&gt;--&lt;component&gt;.json</c>, e.g.
/// <c>image--mcp-gateway.json</c> (Trivy image scan), <c>configuration--helm.json</c> (Trivy config scan) or
/// <c>dependencies--nuget.json</c> (<c>dotnet list package --vulnerable --format json</c>).
/// </summary>
public static class ScanDirectory
{
    /// <summary>Separates the kind from the component name in a file name.</summary>
    public const string Separator = "--";

    /// <summary>
    /// Reads every scan in the directory.
    /// </summary>
    /// <param name="directory">Directory.</param>
    /// <param name="source">Report source.</param>
    /// <param name="commit">Commit scanned, if known.</param>
    /// <param name="now">Report time.</param>
    /// <returns>The report.</returns>
    /// <exception cref="InvalidOperationException">When a file is not named or shaped as expected.</exception>
    public static HealthReport Read(string directory, string source, string? commit, DateTimeOffset now)
    {
        var components = new List<HealthComponent>();
        foreach (var file in System.IO.Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.Ordinal))
        {
            var stem = Path.GetFileNameWithoutExtension(file);
            var parts = stem.Split(Separator, 2);
            if (parts.Length != 2 || !HealthKinds.All.Contains(parts[0]) || parts[1].Length == 0)
            {
                throw new InvalidOperationException($"{Path.GetFileName(file)}: name scans <kind>{Separator}<component>.json with kind one of {string.Join(", ", HealthKinds.All)}.");
            }

            var json = File.ReadAllText(file);
            components.Add(JsonNode.Parse(json)?["projects"] is not null
                ? ScanConverters.FromNuGet(parts[1], json)
                : ScanConverters.FromTrivy(parts[1], parts[0], json));
        }

        return new HealthReport(HealthReport.CurrentSchemaVersion, source, now, commit, components);
    }

    /// <summary>
    /// A Markdown summary for a CI job summary or a pull request comment.
    /// </summary>
    /// <param name="report">Report.</param>
    /// <param name="now">Current time.</param>
    /// <returns>Markdown.</returns>
    public static string Markdown(HealthReport report, DateTimeOffset now)
    {
        static string Counts(SeverityCounts c) => $"{c.Critical} / {c.High} / {c.Medium} / {c.Low}";
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"## Stack health: {HealthReportRules.StateOf(report, now)}");
        text.AppendLine();
        text.AppendLine(CultureInfo.InvariantCulture, $"Source `{report.Source}`, scanned {report.GeneratedAt:yyyy-MM-dd HH:mm} UTC. Counts are critical / high / medium / low.");
        text.AppendLine();
        text.AppendLine("| Component | Kind | State | Findings | Fixable |");
        text.AppendLine("|---|---|---|---|---|");
        foreach (var c in report.Components.OrderByDescending(HealthReportRules.StateOf).ThenBy(c => c.Name, StringComparer.Ordinal))
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"| {c.Name} | {c.Kind} | {HealthReportRules.StateOf(c)} | {Counts(c.Counts)} | {Counts(c.Fixable)} |");
        }

        var urgent = report.Components.SelectMany(c => c.Findings.Where(f => f.Fixed is not null && HealthSeverities.Rank(f.Severity) <= 1).Select(f => (c.Name, f))).ToList();
        if (urgent.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("### Fixable critical and high findings");
            text.AppendLine();
            text.AppendLine("| Component | Id | Severity | Package | Installed | Fixed in |");
            text.AppendLine("|---|---|---|---|---|---|");
            foreach (var (name, f) in urgent.Take(100))
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"| {name} | {f.Id} | {f.Severity} | {f.Package} | {f.Installed} | {f.Fixed} |");
            }
        }

        return text.ToString();
    }
}
