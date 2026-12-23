using Microsoft.Extensions.Configuration;
using Platform.Controls.Catalog;

namespace Platform.Controls.Model;

/// <summary>
/// A control a component implements, registered with <c>AddControl</c> (ADR-0011 decision 9). The registered
/// definitions decide which ids, targets and settings a controls file may use.
/// </summary>
/// <param name="Id">Control key (e.g. <c>token-scopes</c>), from <see cref="ControlKeys"/>.</param>
/// <param name="Title">Short description for reports.</param>
/// <param name="SupportsAudit">Whether <c>audit</c> is meaningful (allow and record a would-be denial).</param>
/// <param name="Targets">Target kinds the control can be overridden for; empty means component-wide only.</param>
public sealed record ControlDefinition(string Id, string Title, bool SupportsAudit, IReadOnlyList<string> Targets)
{
    /// <summary>The control's catalog entry (NIST SP 800-53 references and former ids), or <c>null</c> when it has none.</summary>
    public CatalogEntry? Catalog => ControlCatalog.Find(Id);

    /// <summary>Mode when the controls file does not list the control.</summary>
    public ControlMode DefaultMode { get; init; } = ControlMode.Enforce;

    /// <summary>Whether <c>off</c> is allowed; <c>false</c> for controls whose absence would break a core invariant.</summary>
    public bool AllowsOff { get; init; } = true;

    /// <summary>Whether policy may lower the control to audit for an agent when the file sets <c>allowPolicyOverrides</c>.</summary>
    public bool SupportsPolicyOverrides { get; init; }

    /// <summary>
    /// A pre-ADR-0011 setting that allowed policy overrides: returns the setting's name when it does, so the
    /// override stays allowed for one release with a warning.
    /// </summary>
    public Func<IConfiguration, string?>? LegacyPolicyOverrides { get; init; }

    /// <summary>Type the entry's <c>settings</c> bind to; <c>null</c> when the control takes no settings.</summary>
    public Type? SettingsType { get; init; }

    /// <summary>
    /// Pre-ADR-0011 settings still honoured for one release: returns the modes they imply. Each one is reported as a
    /// deprecation warning, and an explicit entry or override in the controls file wins.
    /// </summary>
    public Func<IConfiguration, IEnumerable<LegacyMode>>? Legacy { get; init; }
}

/// <summary>
/// A mode implied by a deprecated setting.
/// </summary>
/// <param name="Setting">The deprecated setting, named in the warning.</param>
/// <param name="Mode">The mode it implies.</param>
/// <param name="Target">The target it applies to, or <c>null</c> for the component default.</param>
public sealed record LegacyMode(string Setting, ControlMode Mode, ControlTarget? Target = null);
