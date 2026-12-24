using Platform.Controls;
using Platform.Controls.Model;
using Platform.Policy.Client;

namespace Gateway.Core.Pipeline;

/// <summary>
/// Would-be denials of agent-scoped controls that are not enforced for this agent (plan item 7.2, ADR-0011). Two
/// things relax a control: the contract's shadow period, where the controls file sets <c>allowPolicyOverrides</c>
/// (reason <c>shadow:...</c>), and the controls file's own <c>audit</c> mode (reason <c>audit:{control}:...</c>). Both
/// are capped by the floors the policy sets. Identity, sessions, operator enforcement, schema validation, manifest
/// verification and audit are never relaxed this way. Every would-be denial is audited and forwarded to the SIEM.
/// </summary>
public static class ShadowMode
{
    /// <summary>Context item listing would-be denials for this request.</summary>
    public const string ViolationsItem = "shadow.violations";

    /// <summary>Audit reason prefix for allowed requests that would have been denied.</summary>
    public const string ReasonPrefix = "shadow:";

    /// <summary>
    /// Returns whether a control is relaxed (audit) for the request's agent.
    /// </summary>
    /// <param name="context">Request context (policy resolved).</param>
    /// <param name="controls">The gateway's controls.</param>
    /// <param name="controlId">Agent-scoped control id.</param>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when the control is in audit mode for the agent.</returns>
    public static bool IsActive(GatewayContext context, IControls controls, string controlId, DateTimeOffset now) =>
        context.Policy is { } policy && controls.ModeFor(controlId, policy, now) == ControlMode.Audit;

    /// <summary>
    /// Records a would-be denial when the control is not enforced for the agent.
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <param name="controls">The gateway's controls.</param>
    /// <param name="controlId">Agent-scoped control id.</param>
    /// <param name="now">Current time.</param>
    /// <param name="reason">The denial reason that is not enforced.</param>
    /// <returns><c>true</c> when the caller must not enforce (audit or off); <c>false</c> when it must.</returns>
    public static bool TryRecord(GatewayContext context, IControls controls, string controlId, DateTimeOffset now, string reason)
    {
        if (context.Policy is not { } policy) return false;
        var mode = controls.ModeFor(controlId, policy, now);
        if (mode == ControlMode.Enforce) return false;
        if (mode == ControlMode.Off) return true;

        if (!controls.InShadowPeriod(controlId, policy, now))
        {
            ControlAudit.Record(context, controlId, reason);
            return true;
        }

        if (!context.Items.TryGetValue(ViolationsItem, out var existing) || existing is not List<string> violations)
        {
            violations = [];
            context.Items[ViolationsItem] = violations;
        }

        violations.Add(reason);
        return true;
    }

    /// <summary>
    /// Returns the would-be denials recorded for the request.
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <returns>Reasons (empty when none).</returns>
    public static IReadOnlyList<string> Violations(GatewayContext context) =>
        context.Items.TryGetValue(ViolationsItem, out var value) && value is List<string> violations ? violations : [];
}
