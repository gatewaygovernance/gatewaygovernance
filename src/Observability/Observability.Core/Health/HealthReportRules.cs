using System.Text.RegularExpressions;

namespace Observability.Core.Health;

/// <summary>
/// Overall state of a component or the stack.
/// </summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<HealthState>))]
public enum HealthState
{
    /// <summary>No fixable critical or high finding, and the scan is recent.</summary>
    Healthy,

    /// <summary>Critical or high findings with no fix yet, fixable medium findings, or a stale scan.</summary>
    Degraded,

    /// <summary>A critical or high finding has a fix that is not applied.</summary>
    Failing,

    /// <summary>No scan has been reported.</summary>
    Unknown,
}

/// <summary>
/// Limits on a reported scan, and how a scan maps to a <see cref="HealthState"/>.
/// </summary>
public static partial class HealthReportRules
{
    /// <summary>Most components in one report.</summary>
    public const int MaxComponents = 200;

    /// <summary>Most findings kept per component (the most severe).</summary>
    public const int MaxFindings = 100;

    /// <summary>Longest string field.</summary>
    public const int MaxText = 500;

    /// <summary>How old a scan may be before the stack counts as degraded.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(36);

    /// <summary>
    /// Returns the problems with a report; empty when it can be stored.
    /// </summary>
    /// <param name="report">Report.</param>
    /// <param name="now">Current time.</param>
    /// <returns>Problems.</returns>
    public static IEnumerable<string> Problems(HealthReport report, DateTimeOffset now)
    {
        if (report.SchemaVersion != HealthReport.CurrentSchemaVersion) yield return $"schemaVersion must be {HealthReport.CurrentSchemaVersion}.";
        if (!SourcePattern().IsMatch(report.Source ?? string.Empty)) yield return "source must be 1 to 40 lower-case letters, digits or '-'.";
        if (report.GeneratedAt > now.AddMinutes(5) || report.GeneratedAt < now.AddDays(-30)) yield return "generatedAt must be within the last 30 days.";
        if (report.Commit is { Length: > 64 }) yield return "commit is at most 64 characters.";
        if (report.Components is null || report.Components.Count is 0 or > MaxComponents) { yield return $"components must list 1 to {MaxComponents} components."; yield break; }

        foreach (var (component, i) in report.Components.Select((c, i) => (c, i)))
        {
            var path = $"components[{i}]";
            if (string.IsNullOrWhiteSpace(component.Name) || component.Name.Length > 100) yield return $"{path}.name is required (at most 100 characters).";
            if (!HealthKinds.All.Contains(component.Kind ?? string.Empty)) yield return $"{path}.kind must be one of {string.Join(", ", HealthKinds.All)}.";
            if (component.Reference is { Length: > MaxText }) yield return $"{path}.reference is too long.";
            if (component.Counts is null || component.Fixable is null || Negative(component.Counts) || Negative(component.Fixable)) yield return $"{path}: counts must be zero or more.";
            if (component.Findings is null || component.Findings.Count > MaxFindings) { yield return $"{path}.findings lists at most {MaxFindings}."; continue; }
            if (component.Findings.Any(f => string.IsNullOrWhiteSpace(f.Id) || !HealthSeverities.Ordered.Contains(f.Severity) || Longer(f)))
            {
                yield return $"{path}.findings need an id, a severity ({string.Join(", ", HealthSeverities.Ordered)}) and short text fields.";
            }
        }
    }

    /// <summary>
    /// State of one component.
    /// </summary>
    /// <param name="component">Component.</param>
    /// <returns>The state.</returns>
    public static HealthState StateOf(HealthComponent component) =>
        component.Fixable.Critical + component.Fixable.High > 0 ? HealthState.Failing
        : component.Counts.Critical + component.Counts.High + component.Fixable.Medium > 0 ? HealthState.Degraded
        : HealthState.Healthy;

    /// <summary>
    /// State of a report: its worst component, and at least degraded once it is older than <see cref="MaxAge"/>.
    /// </summary>
    /// <param name="report">Report, or <c>null</c> when none was reported.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The state.</returns>
    public static HealthState StateOf(HealthReport? report, DateTimeOffset now)
    {
        if (report is null) return HealthState.Unknown;
        var worst = report.Components.Select(StateOf).DefaultIfEmpty(HealthState.Healthy).Max();
        return worst == HealthState.Healthy && now - report.GeneratedAt > MaxAge ? HealthState.Degraded : worst;
    }

    private static bool Negative(SeverityCounts c) => c.Critical < 0 || c.High < 0 || c.Medium < 0 || c.Low < 0;

    private static bool Longer(HealthFinding f) =>
        new[] { f.Id, f.Package, f.Installed, f.Fixed, f.Title }.Any(s => s is { Length: > MaxText });

    [GeneratedRegex("^[a-z0-9-]{1,40}$")]
    private static partial Regex SourcePattern();
}
