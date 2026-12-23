using Platform.Controls;
using Platform.Controls.Model;
using Platform.Policy.Client;

namespace LlmGateway.Pipeline.Controls;

/// <summary>
/// A control's mode for one call.
/// </summary>
public static class CallControlModes
{
    /// <summary>
    /// Returns a control's mode for the agent (with shadow periods and registry floors) and the routed model: a
    /// justified lowering on either target applies.
    /// </summary>
    /// <param name="controls">The gateway's controls.</param>
    /// <param name="context">Call context, with policy resolved.</param>
    /// <param name="controlId">Control id.</param>
    /// <param name="now">Evaluation time.</param>
    /// <returns>The mode.</returns>
    public static ControlMode ModeForCall(this IControls controls, LlmContext context, string controlId, DateTimeOffset now)
    {
        var agent = controls.ModeFor(controlId, context.RequiredPolicy, now);
        var model = context.Route is { } route ? controls.ModeFor(controlId, ControlTarget.Model(route.ModelKey)) : agent;
        return agent < model ? agent : model;
    }
}
