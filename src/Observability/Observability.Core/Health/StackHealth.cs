namespace Observability.Core.Health;

/// <summary>
/// One component on the stack health page.
/// </summary>
/// <param name="Component">The scanned component.</param>
/// <param name="State">Its state.</param>
public sealed record ComponentHealth(HealthComponent Component, HealthState State);

/// <summary>
/// The latest scan from one source.
/// </summary>
/// <param name="Source">Source.</param>
/// <param name="GeneratedAt">Scan time.</param>
/// <param name="ReceivedAt">When it was reported.</param>
/// <param name="Commit">Commit scanned.</param>
/// <param name="State">State of the source (worst component, degraded when stale).</param>
/// <param name="Stale">Whether the scan is older than <see cref="HealthReportRules.MaxAge"/>.</param>
/// <param name="Totals">Findings by severity.</param>
/// <param name="Fixable">Fixable findings by severity.</param>
/// <param name="Components">Components, worst first.</param>
public sealed record SourceHealth(
    string Source, DateTimeOffset GeneratedAt, DateTimeOffset ReceivedAt, string? Commit, HealthState State, bool Stale,
    SeverityCounts Totals, SeverityCounts Fixable, IReadOnlyList<ComponentHealth> Components)
{
    /// <summary>
    /// Builds a source's view from its latest report.
    /// </summary>
    /// <param name="stored">Latest report.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The view.</returns>
    public static SourceHealth From(StoredHealthReport stored, DateTimeOffset now)
    {
        var report = stored.Report;
        var components = report.Components.Select(c => new ComponentHealth(c, HealthReportRules.StateOf(c)))
            .OrderByDescending(c => c.State).ThenBy(c => c.Component.Name, StringComparer.Ordinal).ToList();
        return new SourceHealth(report.Source, report.GeneratedAt, stored.ReceivedAt, report.Commit, HealthReportRules.StateOf(report, now),
            now - report.GeneratedAt > HealthReportRules.MaxAge,
            report.Components.Aggregate(SeverityCounts.None, (sum, c) => sum + c.Counts),
            report.Components.Aggregate(SeverityCounts.None, (sum, c) => sum + c.Fixable),
            components);
    }
}

/// <summary>
/// The stack health page: the overall state, the latest scan of every source, and 30 days of totals.
/// </summary>
/// <param name="State">Worst state over the sources; unknown when nothing was reported.</param>
/// <param name="Sources">Latest scan per source.</param>
/// <param name="History">Totals per scan over the last 30 days.</param>
public sealed record StackHealth(HealthState State, IReadOnlyList<SourceHealth> Sources, IReadOnlyList<HealthHistoryPoint> History)
{
    /// <summary>
    /// Builds the page from the latest reports and the history.
    /// </summary>
    /// <param name="latest">Latest report per source.</param>
    /// <param name="history">History points.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The page data.</returns>
    public static StackHealth From(IReadOnlyList<StoredHealthReport> latest, IReadOnlyList<HealthHistoryPoint> history, DateTimeOffset now)
    {
        var sources = latest.Select(s => SourceHealth.From(s, now)).OrderBy(s => s.Source, StringComparer.Ordinal).ToList();
        return new StackHealth(sources.Count == 0 ? HealthState.Unknown : sources.Max(s => s.State), sources, history);
    }
}
