using Platform.Controls;
using Platform.Controls.Catalog;
using Platform.Controls.Model;
using Platform.Policy;

namespace Platform.Policy.Client;

/// <summary>
/// The mode of an agent-scoped control for one agent's request (ADR-0011 decision 5): the controls file's mode for
/// the agent, lowered to <c>audit</c> during the contract's shadow period where the file allows policy overrides, and
/// never below a floor the policy source sets for the agent (e.g. the registry keeping a high-risk agent at enforce).
/// </summary>
public static class PolicyControls
{
    /// <summary>
    /// Returns the mode in force for an agent.
    /// </summary>
    /// <param name="controls">The gateway's controls.</param>
    /// <param name="controlId">Agent-targetable control id.</param>
    /// <param name="policy">The agent's effective policy.</param>
    /// <param name="now">Current time.</param>
    /// <param name="target">Target the file's override is looked up for; the agent by default.</param>
    /// <returns>The mode in force.</returns>
    public static ControlMode ModeFor(this IControls controls, string controlId, EffectivePolicyDto policy, DateTimeOffset now, ControlTarget? target = null)
    {
        var mode = controls.ModeFor(controlId, target ?? ControlTarget.Agent(policy.ExternalKey));
        if (mode == ControlMode.Enforce && InShadowPeriod(controls, controlId, policy, now)) mode = ControlMode.Audit;
        return Floor(policy, controlId) is { } floor && floor > mode ? floor : mode;
    }

    /// <summary>
    /// Returns whether the contract's shadow period lowers a control for the agent.
    /// </summary>
    /// <param name="controls">The gateway's controls.</param>
    /// <param name="controlId">Control id.</param>
    /// <param name="policy">The agent's effective policy.</param>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> during a shadow period, where the controls file allows policy overrides.</returns>
    public static bool InShadowPeriod(this IControls controls, string controlId, EffectivePolicyDto policy, DateTimeOffset now) =>
        policy.ShadowUntil is { } until && now < until && controls.AllowsPolicyOverrides(controlId);

    /// <summary>
    /// Returns the strictest floor the policy sets for a control, if any. A registry older than ADR-0029 names it by a
    /// former id.
    /// </summary>
    private static ControlMode? Floor(EffectivePolicyDto policy, string controlId) =>
        policy.ControlFloors?
            .Where(entry => ControlCatalog.Canonical(entry.Key) == controlId)
            .Select(entry => ControlModes.TryParse(entry.Value, out var floor) ? floor : (ControlMode?)null)
            .Max();
}
