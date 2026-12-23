using Observability.Core.Directory;
using Platform.Alerts;

namespace Observability.Core.Analytics;

/// <summary>
/// Builds control-plane alerts (OB-F10): severity, agent, sponsor and a runbook link, routed to the agent's escalation
/// route for that severity with the sponsor as the parallel target (CP-O04).
/// </summary>
public static class ControlPlaneAlerts
{
    /// <summary>Alert kind for a budget burn.</summary>
    public const string BudgetBurn = "budget_burn";

    /// <summary>
    /// Alert kind for a drift signal.
    /// </summary>
    /// <param name="signal">Drift signal.</param>
    /// <returns>Kind.</returns>
    public static string Drift(string signal) => $"drift_{signal}";

    /// <summary>
    /// Builds an alert.
    /// </summary>
    /// <param name="agent">Agent.</param>
    /// <param name="kind">Kind.</param>
    /// <param name="severity">Severity.</param>
    /// <param name="detail">Content-free detail.</param>
    /// <param name="runbookUrl">Base URL of the control-plane runbook.</param>
    /// <param name="now">Current time.</param>
    /// <param name="traceId">Example trace, if any.</param>
    /// <returns>The alert.</returns>
    public static SponsorAlert For(AgentProfile agent, string kind, string severity, string detail, string runbookUrl, DateTimeOffset now, string? traceId = null) =>
        new(agent.Id, agent.SponsorId, kind, detail, traceId ?? string.Empty, now, severity,
            agent.Escalation.FirstOrDefault(r => string.Equals(r.Severity, severity, StringComparison.OrdinalIgnoreCase)),
            $"{runbookUrl}#{kind.Replace('_', '-')}");
}
