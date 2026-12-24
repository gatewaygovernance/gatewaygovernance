using Platform.Controls.Model;
using Platform.Controls.Reporting;

namespace Platform.Controls;

/// <summary>
/// One control as resolved from its definition, the controls file and deprecated settings.
/// </summary>
/// <param name="Definition">Registered definition.</param>
/// <param name="Configured">Component-wide setting, or <c>null</c> for the default.</param>
/// <param name="Overrides">Per-target settings.</param>
/// <param name="Settings">Bound settings from the file, or <c>null</c>.</param>
/// <param name="AllowPolicyOverrides">Whether policy (a contract's shadow period) may lower the control to audit.</param>
public sealed record ResolvedControl(
    ControlDefinition Definition,
    ModeSetting? Configured,
    IReadOnlyDictionary<ControlTarget, ModeSetting> Overrides,
    object? Settings,
    bool AllowPolicyOverrides = false);

/// <summary>
/// The validated controls of one component (see <see cref="ControlSetBuilder"/>). Modes are evaluated against the
/// clock on every call, so an expiring exception takes effect without a restart. When the component has an exception
/// verifier, every exception starts unconfirmed (the control runs at its stricter mode) until the verifier confirms
/// it, and loses confirmation if a later check does not.
/// </summary>
public sealed class ControlSet : IControls
{
    private readonly IReadOnlyDictionary<string, ResolvedControl> _controls;
    private readonly TimeProvider _clock;
    private readonly ControlsReportHeader _header;
    private volatile IReadOnlySet<ExceptionClaim>? _confirmed;

    /// <summary>
    /// Creates the set.
    /// </summary>
    /// <param name="controls">Resolved controls by id.</param>
    /// <param name="header">Report header fields.</param>
    /// <param name="clock">Clock.</param>
    /// <param name="requireConfirmation">Whether exceptions apply only once confirmed by a verifier.</param>
    public ControlSet(IReadOnlyDictionary<string, ResolvedControl> controls, ControlsReportHeader header, TimeProvider clock, bool requireConfirmation = false)
    {
        _controls = controls;
        _header = header;
        _clock = clock;
        _confirmed = requireConfirmation ? new HashSet<ExceptionClaim>() : null;
    }

    /// <summary>Whether exceptions apply only once a verifier confirms them.</summary>
    public bool RequiresConfirmation => _confirmed is not null;

    /// <inheritdoc />
    public ControlMode ModeFor(string controlId, ControlTarget? target = null)
    {
        var control = Find(controlId);
        var now = _clock.GetUtcNow();
        var component = ComponentMode(control, now);
        return target is not null && control.Overrides.TryGetValue(target, out var setting) ? In(control, target, setting, now, component) : component;
    }

    /// <inheritdoc />
    public bool AllowsPolicyOverrides(string controlId) => Find(controlId).AllowPolicyOverrides;

    /// <inheritdoc />
    public T? SettingsFor<T>(string controlId) where T : class => Find(controlId).Settings as T;

    /// <summary>
    /// Every exception the file claims, for a verifier to confirm.
    /// </summary>
    /// <returns>The claims.</returns>
    public IReadOnlyList<ExceptionClaim> ExceptionClaims() =>
        _controls.Values
            .SelectMany(c => c.Overrides.Select(o => Claim(c, o.Key, o.Value)).Prepend(c.Configured is null ? null : Claim(c, null, c.Configured)))
            .OfType<ExceptionClaim>()
            .ToList();

    /// <summary>
    /// Records which claims the verifier confirmed; the rest no longer apply.
    /// </summary>
    /// <param name="confirmed">Confirmed claims.</param>
    public void Confirm(IReadOnlySet<ExceptionClaim> confirmed)
    {
        if (_confirmed is not null) _confirmed = confirmed;
    }

    /// <inheritdoc />
    public ControlsReport Report()
    {
        var now = _clock.GetUtcNow();
        var controls = _controls.Values
            .OrderBy(c => c.Definition.Id, StringComparer.Ordinal)
            .Select(c =>
            {
                var component = ComponentMode(c, now);
                var overrides = c.Overrides
                    .OrderBy(o => o.Key.Kind, StringComparer.Ordinal).ThenBy(o => o.Key.Name, StringComparer.Ordinal)
                    .Select(o => new ControlOverrideReport(
                        o.Key.Kind, o.Key.Name, ControlModes.Name(In(c, o.Key, o.Value, now, component)), o.Value.Source, ExceptionReport(c, o.Key, o.Value), o.Value.NotApplicable))
                    .ToList();
                return new ControlReport(
                    c.Definition.Id, c.Definition.Title, ControlModes.Name(component), c.Configured?.Source ?? ModeSources.Default,
                    c.Configured is null ? null : ExceptionReport(c, null, c.Configured), c.Configured?.NotApplicable, overrides, c.AllowPolicyOverrides,
                    c.Definition.Catalog?.References ?? [], c.Definition.Catalog?.Fit.ToString().ToLowerInvariant());
            })
            .ToList();
        return new ControlsReport(_header.Component, _header.Version, _header.Environment, _header.FileSha256, _header.Profiles, controls, _header.Warnings, now, _header.Integrations);
    }

    /// <summary>
    /// Returns the next time an exception ends and a mode therefore changes, after <paramref name="now"/>.
    /// </summary>
    /// <param name="now">Current time.</param>
    /// <returns>The next change, or <c>null</c> when no exception is pending.</returns>
    public DateTimeOffset? NextChangeAfter(DateTimeOffset now) =>
        _controls.Values
            .SelectMany(c => c.Overrides.Values.Prepend(c.Configured))
            .Select(s => s?.Exception?.EndsAt)
            .Where(end => end > now)
            .Min();

    /// <summary>
    /// Returns a registered control.
    /// </summary>
    private ResolvedControl Find(string controlId) =>
        _controls.TryGetValue(controlId, out var control)
            ? control
            : throw new InvalidOperationException($"Control '{controlId}' is not registered; add it with AddControl.");

    /// <summary>
    /// Returns the component-wide mode in force.
    /// </summary>
    private ControlMode ComponentMode(ResolvedControl control, DateTimeOffset now) =>
        control.Configured is { } configured ? In(control, null, configured, now, control.Definition.DefaultMode) : control.Definition.DefaultMode;

    /// <summary>
    /// Returns a setting's mode in force: its fallback when its exception has expired or is not confirmed.
    /// </summary>
    private ControlMode In(ResolvedControl control, ControlTarget? target, ModeSetting setting, DateTimeOffset now, ControlMode fallback) =>
        IsConfirmed(control, target, setting) ? setting.At(now, fallback) : fallback;

    /// <summary>
    /// Returns whether a setting's exception (if any) is confirmed.
    /// </summary>
    private bool IsConfirmed(ResolvedControl control, ControlTarget? target, ModeSetting setting) =>
        _confirmed is not { } confirmed || Claim(control, target, setting) is not { } claim || confirmed.Contains(claim);

    /// <summary>
    /// Returns the claim a setting's exception makes.
    /// </summary>
    private ExceptionClaim? Claim(ResolvedControl control, ControlTarget? target, ModeSetting setting) =>
        setting.Exception is { } exception ? new ExceptionClaim(_header.Component, control.Definition.Id, target, exception.Id, exception.Expires) : null;

    /// <summary>
    /// Returns a setting's exception for the report.
    /// </summary>
    private ControlExceptionReport? ExceptionReport(ResolvedControl control, ControlTarget? target, ModeSetting setting) =>
        setting.Exception is { } exception
            ? new ControlExceptionReport(exception.Id, exception.Expires, _confirmed is null ? null : IsConfirmed(control, target, setting))
            : null;
}

/// <summary>
/// Fixed report fields.
/// </summary>
/// <param name="Component">Component name.</param>
/// <param name="Version">Component version.</param>
/// <param name="Environment">Host environment.</param>
/// <param name="FileSha256">Controls file hash.</param>
/// <param name="Profiles">Active profiles.</param>
/// <param name="Warnings">Validation warnings.</param>
/// <param name="Integrations">Configured optional dependencies.</param>
public sealed record ControlsReportHeader(
    string Component,
    string? Version,
    string Environment,
    string? FileSha256,
    IReadOnlyList<string> Profiles,
    IReadOnlyList<string> Warnings,
    IReadOnlyDictionary<string, string> Integrations);
