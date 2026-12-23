using Platform.Controls.Model;

namespace Gateway.Core.Pipeline;

/// <summary>
/// Would-be denials of controls running in <c>audit</c> mode (ADR-0011 decision 2): the request is allowed and the
/// audit event carries the reason <c>audit:{control}:{reason}</c>, which also marks it for the SIEM.
/// </summary>
public static class ControlAudit
{
    /// <summary>Context item listing this request's findings.</summary>
    public const string FindingsItem = "controls.audit";

    /// <summary>Audit reason prefix for findings.</summary>
    public const string ReasonPrefix = "audit:";

    /// <summary>
    /// Records a would-be denial.
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <param name="controlId">Control id.</param>
    /// <param name="reason">The denial reason that was not enforced.</param>
    public static void Record(GatewayContext context, string controlId, string reason) => Record(context, Finding(controlId, reason));

    /// <summary>
    /// Records a finding already formatted as <c>{control}:{reason}</c>.
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <param name="finding">The finding.</param>
    public static void Record(GatewayContext context, string finding)
    {
        if (!context.Items.TryGetValue(FindingsItem, out var existing) || existing is not List<string> findings)
        {
            findings = [];
            context.Items[FindingsItem] = findings;
        }

        if (!findings.Contains(finding, StringComparer.Ordinal)) findings.Add(finding);
    }

    /// <summary>
    /// Formats a finding.
    /// </summary>
    /// <param name="controlId">Control id.</param>
    /// <param name="reason">Denial reason.</param>
    /// <returns><c>{control}:{reason}</c>.</returns>
    public static string Finding(string controlId, string reason) => ControlFinding.Format(controlId, reason);

    /// <summary>
    /// Returns the request's findings.
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <returns>Findings in the order recorded; empty when none.</returns>
    public static IReadOnlyList<string> Findings(GatewayContext context) =>
        context.Items.TryGetValue(FindingsItem, out var value) && value is List<string> findings ? findings : [];
}
