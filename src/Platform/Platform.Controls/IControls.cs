using Platform.Controls.Model;
using Platform.Controls.Reporting;

namespace Platform.Controls;

/// <summary>
/// The component's controls in force (ADR-0011). Stages and rules ask for a control's mode instead of reading their
/// own switch.
/// </summary>
public interface IControls
{
    /// <summary>
    /// Returns the mode in force for a control, for a target when one is given.
    /// </summary>
    /// <param name="controlId">Control id (must be registered).</param>
    /// <param name="target">Target being evaluated, or <c>null</c> for the component default.</param>
    /// <returns>The mode in force now.</returns>
    ControlMode ModeFor(string controlId, ControlTarget? target = null);

    /// <summary>
    /// Returns whether policy may lower a control to audit for one agent (a contract's shadow period, ADR-0011
    /// decision 5). Set per control with <c>allowPolicyOverrides</c> in the controls file.
    /// </summary>
    /// <param name="controlId">Control id (must be registered).</param>
    /// <returns><c>true</c> when the controls file allows it.</returns>
    bool AllowsPolicyOverrides(string controlId);

    /// <summary>
    /// Returns a control's settings from its controls-file entry.
    /// </summary>
    /// <typeparam name="T">The control's registered settings type.</typeparam>
    /// <param name="controlId">Control id.</param>
    /// <returns>The settings, or <c>null</c> when the entry gives none.</returns>
    T? SettingsFor<T>(string controlId) where T : class;

    /// <summary>
    /// Returns the effective-controls report (ADR-0011 decision 7).
    /// </summary>
    /// <returns>The report as of now.</returns>
    ControlsReport Report();
}
