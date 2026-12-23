using Gateway.Core.Inspection;
using Microsoft.Extensions.Options;

namespace Gateway.Inspection;

/// <summary>
/// A minimum inspection mode for agents at or above a risk tier, optionally for one persona (GR-F04, GR-06, ADR-0015
/// decision 3). Rows are cumulative: a tier-3 row also applies at tier 4.
/// </summary>
public sealed class InspectionPolicyRule
{
    /// <summary>Lowest risk tier the row applies to (1-4).</summary>
    public int Tier { get; set; }

    /// <summary>Persona the row is limited to; <c>null</c> for every persona.</summary>
    public string? Persona { get; set; }

    /// <summary>Minimum mode.</summary>
    public InspectionMode Mode { get; set; }
}

/// <summary>
/// A governed suppression of one finding kind for one server, or one tool on it (GR-F05, ADR-0015 decision 4). It has
/// an owner, a reason and an expiry; an expired suppression is ignored.
/// </summary>
public sealed class SuppressionOptions
{
    /// <summary>Reference, e.g. <c>SUP-2026-003</c>.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Finding kind (e.g. <c>member-id</c>).</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Server key.</summary>
    public string Server { get; set; } = string.Empty;

    /// <summary>Tool on the server; <c>null</c> for every capability of the server.</summary>
    public string? Tool { get; set; }

    /// <summary>Accountable person.</summary>
    public string Owner { get; set; } = string.Empty;

    /// <summary>Why the finding is a false positive here.</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>Last day the suppression applies.</summary>
    public DateOnly Expires { get; set; }
}

/// <summary>
/// Applies the inspection policy and suppressions.
/// </summary>
public static class InspectionPolicy
{
    /// <summary>Longest a suppression may run from the day it is loaded.</summary>
    public const int MaxSuppressionDays = 180;

    /// <summary>Finding source that suppressions never apply to in block mode.</summary>
    private const string PromptInjectionHook = "prompt-injection";

    /// <summary>
    /// Returns the minimum mode for an agent's tier and the caller's persona, or <c>null</c> when no row applies.
    /// </summary>
    /// <param name="rules">Policy rows.</param>
    /// <param name="tier">Agent risk tier, if known.</param>
    /// <param name="persona">Caller persona.</param>
    /// <returns>The floor.</returns>
    public static InspectionMode? Floor(IEnumerable<InspectionPolicyRule> rules, int? tier, string? persona)
    {
        var matching = rules.Where(r => tier >= r.Tier && (r.Persona is null || r.Persona == persona)).Select(r => r.Mode).ToList();
        return matching.Count == 0 ? null : matching.Max();
    }

    /// <summary>
    /// Clears the violation of findings an active suppression covers. Block-mode prompt-injection findings are never
    /// suppressed.
    /// </summary>
    /// <param name="findings">Findings.</param>
    /// <param name="suppressions">Suppressions.</param>
    /// <param name="server">Server key.</param>
    /// <param name="tool">Capability name.</param>
    /// <param name="today">Current day.</param>
    /// <returns>The findings, with suppressed violations cleared.</returns>
    public static List<InspectionFinding> Suppress(IReadOnlyList<InspectionFinding> findings, IReadOnlyList<SuppressionOptions> suppressions, string? server, string tool, DateOnly today)
    {
        var active = suppressions.Where(s => s.Expires >= today && s.Server == server && (s.Tool is null || s.Tool == tool)).ToList();
        if (active.Count == 0) return [.. findings];
        return [.. findings.Select(f =>
            f.Violation is { } mode && !(f.Hook == PromptInjectionHook && mode == InspectionMode.Block) && active.Any(s => s.Kind == f.Kind)
                ? f with { Violation = null }
                : f)];
    }
}

/// <summary>
/// Validates the policy and suppressions at startup: tiers 1-4, and suppressions with an id, kind, server, owner and
/// reason that end within <see cref="InspectionPolicy.MaxSuppressionDays"/> days.
/// </summary>
/// <param name="clock">Time source.</param>
public sealed class InspectionPolicyValidator(TimeProvider clock) : IValidateOptions<InspectionOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, InspectionOptions options)
    {
        var errors = new List<string>();
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        foreach (var rule in options.Policy.Where(r => r.Tier is < 1 or > 4)) errors.Add($"Inspection:Policy tier {rule.Tier} is not 1-4.");
        foreach (var s in options.Suppressions)
        {
            if (new[] { s.Id, s.Kind, s.Server, s.Owner, s.Reason }.Any(string.IsNullOrWhiteSpace)) errors.Add($"Suppression '{s.Id}' needs an id, kind, server, owner and reason.");
            if (s.Expires > today.AddDays(InspectionPolicy.MaxSuppressionDays)) errors.Add($"Suppression '{s.Id}' runs past {InspectionPolicy.MaxSuppressionDays} days.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
