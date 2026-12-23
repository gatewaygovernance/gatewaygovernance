namespace Observability.Core.Health;

/// <summary>
/// A stored scan report.
/// </summary>
/// <param name="Id">Report id.</param>
/// <param name="ReceivedAt">When the control plane accepted it.</param>
/// <param name="ReportedBy">Subject of the reporting identity.</param>
/// <param name="Report">The report.</param>
public sealed record StoredHealthReport(Guid Id, DateTimeOffset ReceivedAt, string ReportedBy, HealthReport Report);

/// <summary>
/// One point of a source's history.
/// </summary>
/// <param name="Source">Source.</param>
/// <param name="GeneratedAt">Scan time.</param>
/// <param name="Totals">Findings by severity over all components.</param>
/// <param name="Fixable">Fixable findings by severity.</param>
public sealed record HealthHistoryPoint(string Source, DateTimeOffset GeneratedAt, SeverityCounts Totals, SeverityCounts Fixable);

/// <summary>
/// Scan reports for the stack health page.
/// </summary>
public interface IHealthReportStore
{
    /// <summary>
    /// Stores a report and drops reports older than the retention.
    /// </summary>
    /// <param name="report">Report.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    Task SaveAsync(StoredHealthReport report, CancellationToken cancellationToken);

    /// <summary>
    /// The latest report of every source.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Latest reports, by source.</returns>
    Task<IReadOnlyList<StoredHealthReport>> LatestAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Totals of every report since a time, oldest first.
    /// </summary>
    /// <param name="since">Earliest scan time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>History points.</returns>
    Task<IReadOnlyList<HealthHistoryPoint>> HistoryAsync(DateTimeOffset since, CancellationToken cancellationToken);
}
