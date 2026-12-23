using Platform.Policy;

namespace Platform.Alerts;

/// <summary>
/// An alert for an agent's sponsor (rate-limits: ceiling breaches; break-glass use), carrying the agent's escalation route
/// for its severity (ADR-0016 decision 3). Without a route the sponsor receives it.
/// </summary>
/// <param name="AgentId">Agent id.</param>
/// <param name="SponsorId">Sponsor person id.</param>
/// <param name="Kind">rate_limit_breach, agent_auto_suspended, break_glass_used or inspection_{outcome}.</param>
/// <param name="Detail">Short, content-free detail (tool name, rate and ceiling).</param>
/// <param name="TraceId">Trace id of the triggering call.</param>
/// <param name="OccurredAt">Time of the event.</param>
/// <param name="Severity"><c>info</c>, <c>warn</c> or <c>critical</c>.</param>
/// <param name="Route">The agent's route for the severity, or <c>null</c> when the sponsor is the recipient.</param>
/// <param name="Runbook">Link to the runbook section for this kind of alert (OB-F10), if any.</param>
public sealed record SponsorAlert(
    Guid AgentId,
    Guid SponsorId,
    string Kind,
    string Detail,
    string TraceId,
    DateTimeOffset OccurredAt,
    string Severity = AlertSeverity.Warn,
    PolicyEscalationRouteDto? Route = null,
    string? Runbook = null)
{
    /// <summary>
    /// Builds an alert for the policy's agent, routed by severity.
    /// </summary>
    /// <param name="policy">The agent's effective policy.</param>
    /// <param name="kind">Alert kind.</param>
    /// <param name="severity">Severity (<see cref="AlertSeverity"/>).</param>
    /// <param name="detail">Short, content-free detail.</param>
    /// <param name="traceId">Trace id of the triggering call.</param>
    /// <param name="occurredAt">Time of the event.</param>
    /// <returns>The alert.</returns>
    public static SponsorAlert For(EffectivePolicyDto policy, string kind, string severity, string detail, string traceId, DateTimeOffset occurredAt) =>
        new(policy.AgentId, policy.SponsorId, kind, detail, traceId, occurredAt, severity,
            policy.Escalation?.FirstOrDefault(r => string.Equals(r.Severity, severity, StringComparison.OrdinalIgnoreCase)));
}

/// <summary>
/// Alert severities, matching the registry's escalation route severities.
/// </summary>
public static class AlertSeverity
{
    /// <summary>Needs attention within working hours.</summary>
    public const string Warn = "warn";

    /// <summary>Needs attention now: a call was blocked, an agent suspended, or emergency access used.</summary>
    public const string Critical = "critical";
}

/// <summary>
/// Publishes sponsor alerts (to the <c>sponsor-alerts</c> topic, consumed by notification and SIEM pipelines).
/// </summary>
public interface ISponsorAlertPublisher
{
    /// <summary>
    /// Publishes an alert. Implementations de-duplicate bursts so a sponsor gets one alert per agent, kind and window.
    /// </summary>
    /// <param name="alert">Alert.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task completing when published (or suppressed as a duplicate).</returns>
    Task PublishAsync(SponsorAlert alert, CancellationToken cancellationToken);
}
