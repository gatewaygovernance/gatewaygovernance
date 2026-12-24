namespace Platform.Controls.Reporting;

/// <summary>
/// What a running component enforces (ADR-0011 decision 7): emitted at startup and whenever an exception expires, and
/// served read-only to administrators.
/// </summary>
/// <param name="Component">Component name.</param>
/// <param name="Version">Component version.</param>
/// <param name="Environment">Host environment name.</param>
/// <param name="FileSha256">Hash of the controls file, or <c>null</c> when none is deployed (every control at its default).</param>
/// <param name="Profiles">Active compliance profiles.</param>
/// <param name="Controls">Every registered control.</param>
/// <param name="Warnings">Validation warnings (deprecated settings, expiring exceptions, Development relaxations).</param>
/// <param name="GeneratedAt">When the report was produced.</param>
/// <param name="Integrations">Optional dependencies the component was configured with (e.g. <c>policy: registry</c>).</param>
public sealed record ControlsReport(
    string Component,
    string? Version,
    string Environment,
    string? FileSha256,
    IReadOnlyList<string> Profiles,
    IReadOnlyList<ControlReport> Controls,
    IReadOnlyList<string> Warnings,
    DateTimeOffset GeneratedAt,
    IReadOnlyDictionary<string, string> Integrations);

/// <summary>
/// One control in the report.
/// </summary>
/// <param name="Id">Control id.</param>
/// <param name="Title">Description.</param>
/// <param name="Mode">Component-wide mode in force.</param>
/// <param name="Source">Where the mode came from (<c>default</c>, <c>file</c>, <c>legacy</c>).</param>
/// <param name="Exception">Exception lowering it, if any.</param>
/// <param name="NotApplicable">Why it does not apply, if it is off permanently.</param>
/// <param name="Overrides">Per-target modes.</param>
/// <param name="AllowPolicyOverrides">Whether policy (a contract's shadow period) may lower it to audit.</param>
/// <param name="References">NIST SP 800-53 Rev. 5 control ids, primary first.</param>
/// <param name="ReferenceFit">How closely it matches the primary one: <c>exact</c>, <c>partial</c> or <c>broad</c>.</param>
public sealed record ControlReport(
    string Id,
    string Title,
    string Mode,
    string Source,
    ControlExceptionReport? Exception,
    string? NotApplicable,
    IReadOnlyList<ControlOverrideReport> Overrides,
    bool AllowPolicyOverrides,
    IReadOnlyList<string> References,
    string? ReferenceFit);

/// <summary>
/// A per-target mode in the report.
/// </summary>
/// <param name="Kind">Target kind.</param>
/// <param name="Target">Target name.</param>
/// <param name="Mode">Mode in force.</param>
/// <param name="Source">Where the mode came from.</param>
/// <param name="Exception">Exception lowering it, if any.</param>
/// <param name="NotApplicable">Why it does not apply, if it is off permanently.</param>
public sealed record ControlOverrideReport(string Kind, string Target, string Mode, string Source, ControlExceptionReport? Exception, string? NotApplicable);

/// <summary>
/// An exception in the report.
/// </summary>
/// <param name="Id">Exception id.</param>
/// <param name="Expires">Last day it applies.</param>
/// <param name="Confirmed">Whether an approval source confirmed it; <c>null</c> when the component has none.</param>
public sealed record ControlExceptionReport(string Id, DateOnly Expires, bool? Confirmed);
