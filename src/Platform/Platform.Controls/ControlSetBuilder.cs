using System.Globalization;
using Microsoft.Extensions.Configuration;
using Platform.Controls.Loading;
using Platform.Controls.Model;

namespace Platform.Controls;

/// <summary>
/// Everything a component's controls are built from.
/// </summary>
/// <param name="Component">Component name (<c>mcp-gateway</c>, <c>registry</c>).</param>
/// <param name="Version">Component version for the report.</param>
/// <param name="Environment">Host environment name.</param>
/// <param name="IsDevelopment">Whether the host runs in Development, where lowering needs no exception and profile minimums only warn.</param>
/// <param name="Definitions">Registered controls.</param>
/// <param name="File">The controls file, or <c>null</c> when none is deployed.</param>
/// <param name="Configuration">Application configuration, for deprecated settings.</param>
/// <param name="Profiles">Composed profile rules.</param>
/// <param name="MaxExceptionDays">Platform limit on exception length; a profile may lower it.</param>
/// <param name="Now">Validation time.</param>
/// <param name="Integrations">Configured optional dependencies, for the report.</param>
/// <param name="RequireConfirmation">Whether exceptions apply only once an approval source confirms them.</param>
public sealed record ControlsInput(
    string Component,
    string? Version,
    string Environment,
    bool IsDevelopment,
    IReadOnlyList<ControlDefinition> Definitions,
    ControlsFile? File,
    IConfiguration Configuration,
    ProfileControlRules Profiles,
    int MaxExceptionDays,
    DateTimeOffset Now,
    IReadOnlyDictionary<string, string>? Integrations = null,
    bool RequireConfirmation = false);

/// <summary>
/// The outcome of validating a component's controls: the set when valid, and every error and warning.
/// </summary>
/// <param name="Set">The controls, or <c>null</c> when there are errors.</param>
/// <param name="Errors">Problems that stop the component.</param>
/// <param name="Warnings">Problems reported but tolerated.</param>
public sealed record ControlsValidation(ControlSet? Set, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings);

/// <summary>
/// Validates a controls file against the registered controls and the active profiles (ADR-0011 decisions 1–6, 8) and
/// resolves it into a <see cref="ControlSet"/>. The same checks run in the pipeline (<c>--validate-controls</c>) and at
/// startup.
/// </summary>
public static class ControlSetBuilder
{
    /// <summary>Exceptions ending within this many days are reported as warnings.</summary>
    public const int ExpiryWarningDays = 14;

    /// <summary>
    /// Validates and resolves the controls.
    /// </summary>
    /// <param name="input">Inputs.</param>
    /// <param name="clock">Clock the resolved set evaluates exceptions against.</param>
    /// <returns>The validation outcome.</returns>
    public static ControlsValidation Build(ControlsInput input, TimeProvider clock)
    {
        var context = new BuildContext(input);
        var document = FormerControlIds.Replace(input.File?.Document ?? new ControlsDocument(), context.Errors, context.Warnings);
        context.Warnings.AddRange(input.Profiles.Warnings);
        var definitions = input.Definitions.ToDictionary(d => d.Id, StringComparer.Ordinal);

        if (input.File is not null && document.Component != input.Component)
        {
            context.Error($"{Where(input)} is for component '{document.Component}', not '{input.Component}'.");
        }

        foreach (var id in document.Controls.Keys.Where(id => !definitions.ContainsKey(id)))
        {
            context.Error($"controls.{id}: unknown control for component '{input.Component}'.");
        }

        CheckOverrideKeys(document, definitions, context);

        var resolved = input.Definitions.ToDictionary(
            d => d.Id,
            d => Resolve(d, document, context),
            StringComparer.Ordinal);

        if (context.Errors.Count > 0) return new ControlsValidation(null, context.Errors, context.Warnings);

        var header = new ControlsReportHeader(
            input.Component, input.Version, input.Environment, input.File?.Sha256, input.Profiles.Profiles, context.Warnings, input.Integrations ?? new Dictionary<string, string>());
        return new ControlsValidation(new ControlSet(resolved, header, clock, input.RequireConfirmation), [], context.Warnings);
    }

    /// <summary>
    /// Reports override kinds and ids the definitions do not allow.
    /// </summary>
    private static void CheckOverrideKeys(ControlsDocument document, Dictionary<string, ControlDefinition> definitions, BuildContext context)
    {
        foreach (var (kind, targets) in document.Overrides)
        {
            foreach (var (target, entries) in targets)
            {
                foreach (var id in entries.Keys)
                {
                    if (!definitions.TryGetValue(id, out var definition))
                    {
                        context.Error($"overrides.{kind}.{target}.{id}: unknown control.");
                    }
                    else if (!definition.Targets.Contains(kind, StringComparer.Ordinal))
                    {
                        var allowed = definition.Targets.Count == 0 ? "none" : string.Join(", ", definition.Targets);
                        context.Error($"overrides.{kind}.{target}.{id}: {id} cannot be overridden for '{kind}' (allowed: {allowed}).");
                    }
                }
            }
        }
    }

    /// <summary>
    /// Resolves one control: its component-wide setting, settings and overrides, from the file or deprecated settings.
    /// </summary>
    private static ResolvedControl Resolve(ControlDefinition definition, ControlsDocument document, BuildContext context)
    {
        var legacy = (definition.Legacy?.Invoke(context.Input.Configuration) ?? []).ToList();
        var entry = document.Controls.GetValueOrDefault(definition.Id);
        var location = $"controls.{definition.Id}";

        var configured = entry is { Mode: not null } || entry?.Exception is not null || entry?.NotApplicable is not null
            ? Parse(definition, location, entry.Mode, entry.Exception, entry.NotApplicable, definition.DefaultMode, context)
            : Legacy(definition, legacy.FirstOrDefault(l => l.Target is null), definition.DefaultMode, context);
        var basis = configured?.Mode ?? definition.DefaultMode;

        var overrides = new Dictionary<ControlTarget, ModeSetting>();
        foreach (var (kind, targets) in document.Overrides.Where(o => definition.Targets.Contains(o.Key, StringComparer.Ordinal)))
        {
            foreach (var (name, entries) in targets)
            {
                if (!entries.TryGetValue(definition.Id, out var item)) continue;
                var setting = Parse(definition, $"overrides.{kind}.{name}.{definition.Id}", item.Mode ?? string.Empty, item.Exception, item.NotApplicable, basis, context);
                if (setting is not null) overrides[new ControlTarget(kind, name)] = setting;
            }
        }

        foreach (var item in legacy.Where(l => l.Target is not null && !overrides.ContainsKey(l.Target)))
        {
            if (Legacy(definition, item, basis, context) is { } setting) overrides[item.Target!] = setting;
        }

        return new ResolvedControl(definition, configured, overrides, BindSettings(definition, entry, location, context), PolicyOverrides(definition, entry, location, context));
    }

    /// <summary>
    /// Resolves <c>allowPolicyOverrides</c> from the file or a deprecated setting, for controls that support it.
    /// </summary>
    private static bool PolicyOverrides(ControlDefinition definition, ControlEntryDocument? entry, string location, BuildContext context)
    {
        if (entry?.AllowPolicyOverrides is { } allowed)
        {
            if (allowed && !definition.SupportsPolicyOverrides) context.Error($"{location}: {definition.Id} does not support allowPolicyOverrides.");
            return allowed && definition.SupportsPolicyOverrides;
        }

        if (definition.LegacyPolicyOverrides?.Invoke(context.Input.Configuration) is not { } setting) return false;
        context.Warning($"{setting} is deprecated; it sets allowPolicyOverrides on {definition.Id}. Move it to the controls file.");
        return true;
    }

    /// <summary>
    /// Parses and validates one written mode against the mode it would lower and the profiles' requirements.
    /// </summary>
    private static ModeSetting? Parse(
        ControlDefinition definition, string location, string? modeText, ControlExceptionDocument? exceptionDocument, string? notApplicable, ControlMode basis, BuildContext context)
    {
        if (!ControlModes.TryParse(modeText ?? ControlModes.Name(basis), out var mode))
        {
            context.Error($"{location}: mode '{modeText}' is not one of enforce, audit, off.");
            return null;
        }

        if (mode == ControlMode.Audit && !definition.SupportsAudit) context.Error($"{location}: {definition.Id} does not support audit mode.");
        if (mode == ControlMode.Off && !definition.AllowsOff) context.Error($"{location}: {definition.Id} cannot be turned off.");

        var exception = ParseException(location, exceptionDocument, context);
        if (exception is not null && notApplicable is not null) context.Error($"{location}: give either an exception or notApplicable, not both.");
        if (notApplicable is not null && (mode != ControlMode.Off || string.IsNullOrWhiteSpace(notApplicable)))
        {
            context.Error($"{location}: notApplicable needs mode off and a reason.");
        }

        if (mode < basis)
        {
            CheckLowering(location, mode, basis, exception, notApplicable, context);
        }
        else if (exception is not null || notApplicable is not null)
        {
            context.Warning($"{location}: mode {ControlModes.Name(mode)} does not lower the control, so its exception or notApplicable is not needed.");
        }

        CheckProfile(definition, location, mode, exception, notApplicable, context);
        return new ModeSetting(mode, ModeSources.File, exception, notApplicable);
    }

    /// <summary>
    /// Requires a lowered mode to carry an unexpired exception within the allowed length, or a not-applicable reason.
    /// </summary>
    private static void CheckLowering(string location, ControlMode mode, ControlMode basis, ControlException? exception, string? notApplicable, BuildContext context)
    {
        var lowering = $"{location}: lowering from {ControlModes.Name(basis)} to {ControlModes.Name(mode)}";
        if (notApplicable is not null) return;
        if (exception is null)
        {
            if (context.Input.IsDevelopment) context.Warning($"{lowering} has no exception (allowed in Development only).");
            else context.Error($"{lowering} needs an exception ({{ id, expires }}) or, for mode off, notApplicable.");
            return;
        }

        var today = DateOnly.FromDateTime(context.Input.Now.UtcDateTime);
        var maxDays = Math.Min(context.Input.MaxExceptionDays, context.Input.Profiles.MaxExceptionDays ?? int.MaxValue);
        if (!exception.AppliesAt(context.Input.Now))
        {
            context.Error($"{lowering}: exception {exception.Id} expired on {Format(exception.Expires)}.");
        }
        else if (exception.Expires > today.AddDays(maxDays))
        {
            context.Error($"{lowering}: exception {exception.Id} runs to {Format(exception.Expires)}, beyond the {maxDays}-day limit.");
        }
        else if (exception.Expires <= today.AddDays(ExpiryWarningDays))
        {
            context.Warning($"{lowering}: exception {exception.Id} expires on {Format(exception.Expires)}.");
        }
    }

    /// <summary>
    /// Refuses a mode below a profile's minimum unless the profile allows exceptions and one is given.
    /// </summary>
    private static void CheckProfile(ControlDefinition definition, string location, ControlMode mode, ControlException? exception, string? notApplicable, BuildContext context)
    {
        if (context.Input.Profiles.For(definition.Id) is not { } required || mode >= required.MinimumMode) return;

        var allowed = required.ExceptionsAllowed && exception is not null && notApplicable is null;
        if (allowed) return;

        var message = required.ExceptionsAllowed
            ? $"{location}: the active profiles require {definition.Id} at {ControlModes.Name(required.MinimumMode)} or above unless an exception is given."
            : $"{location}: the active profiles require {definition.Id} at {ControlModes.Name(required.MinimumMode)} or above, with no exceptions.";
        if (context.Input.IsDevelopment) context.Warning(message + " (tolerated in Development only)");
        else context.Error(message);
    }

    /// <summary>
    /// Turns a deprecated setting into a mode, warning that it should move to the controls file.
    /// </summary>
    private static ModeSetting? Legacy(ControlDefinition definition, LegacyMode? legacy, ControlMode basis, BuildContext context)
    {
        if (legacy is null) return null;
        var scope = legacy.Target is null ? string.Empty : $" for {legacy.Target}";
        context.Warning($"{legacy.Setting} is deprecated; it sets {definition.Id}{scope} to {ControlModes.Name(legacy.Mode)}. Move it to the controls file.");
        if (legacy.Mode == ControlMode.Audit && !definition.SupportsAudit) context.Error($"{legacy.Setting}: {definition.Id} does not support audit mode.");
        if (legacy.Mode == ControlMode.Off && !definition.AllowsOff) context.Error($"{legacy.Setting}: {definition.Id} cannot be turned off.");
        CheckProfile(definition, legacy.Setting, legacy.Mode, null, null, context);
        return legacy.Mode == basis ? null : new ModeSetting(legacy.Mode, ModeSources.Legacy);
    }

    /// <summary>
    /// Parses an exception's id and expiry.
    /// </summary>
    private static ControlException? ParseException(string location, ControlExceptionDocument? document, BuildContext context)
    {
        if (document is null) return null;
        if (string.IsNullOrWhiteSpace(document.Id)) context.Error($"{location}.exception: id is required.");
        if (!DateOnly.TryParseExact(document.Expires, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expires))
        {
            context.Error($"{location}.exception: expires must be a date (yyyy-MM-dd), not '{document.Expires}'.");
            return null;
        }

        return string.IsNullOrWhiteSpace(document.Id) ? null : new ControlException(document.Id.Trim(), expires);
    }

    /// <summary>
    /// Binds the entry's settings to the control's settings type.
    /// </summary>
    private static object? BindSettings(ControlDefinition definition, ControlEntryDocument? entry, string location, BuildContext context)
    {
        if (entry?.Settings is not { } settings) return null;
        if (definition.SettingsType is null)
        {
            context.Error($"{location}.settings: {definition.Id} takes no settings.");
            return null;
        }

        try
        {
            var bound = SettingsSection.Bind(SettingsSection.From(settings), definition.SettingsType);
            if (bound is IValidatedSettings validated)
            {
                foreach (var error in validated.Validate()) context.Error($"{location}.settings: {error}");
            }

            return bound;
        }
        catch (InvalidOperationException ex)
        {
            context.Error($"{location}.settings: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Names the controls file in messages.
    /// </summary>
    private static string Where(ControlsInput input) => input.File is null ? "The controls file" : $"'{input.File.Path}'";

    /// <summary>
    /// Formats a date for messages.
    /// </summary>
    private static string Format(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// Collects errors and warnings while building.
    /// </summary>
    /// <param name="input">Inputs.</param>
    private sealed class BuildContext(ControlsInput input)
    {
        /// <summary>Inputs.</summary>
        public ControlsInput Input => input;

        /// <summary>Errors so far.</summary>
        public List<string> Errors { get; } = [];

        /// <summary>Warnings so far.</summary>
        public List<string> Warnings { get; } = [];

        /// <summary>Adds an error.</summary>
        public void Error(string message) => Errors.Add(message);

        /// <summary>Adds a warning.</summary>
        public void Warning(string message) => Warnings.Add(message);
    }
}
