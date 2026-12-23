namespace Platform.Controls.Reporting;

/// <summary>
/// Sends the effective-controls report somewhere durable (the component's audit trail, the SIEM). Each component
/// registers its own; the report is always logged regardless.
/// </summary>
public interface IControlsReportPublisher
{
    /// <summary>
    /// Publishes a report.
    /// </summary>
    /// <param name="report">The report.</param>
    /// <param name="reason">Why it is published (<see cref="ControlsReportReasons"/>).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the report is accepted.</returns>
    Task PublishAsync(ControlsReport report, string reason, CancellationToken cancellationToken);
}

/// <summary>
/// Why a report is published.
/// </summary>
public static class ControlsReportReasons
{
    /// <summary>The component started.</summary>
    public const string Startup = "startup";

    /// <summary>An exception ended, so a mode returned to its stricter fallback.</summary>
    public const string ExceptionExpired = "exception_expired";

    /// <summary>Re-confirmation with the approval source changed which exceptions apply (e.g. one was revoked).</summary>
    public const string ExceptionsRechecked = "exceptions_rechecked";
}
