using Platform.Guardrail.Safety;

namespace LlmGateway.Pipeline.Inspection;

/// <summary>
/// Inspection modes, ordered from least to most strict so they compare with <c>&lt;</c> (ADR-0015).
/// </summary>
public enum InspectionMode
{
    /// <summary>Record a sample; the text passes.</summary>
    Sample = 0,

    /// <summary>Record and alert; the text passes.</summary>
    Flag = 1,

    /// <summary>Replace the finding with <c>[REDACTED:&lt;kind&gt;]</c>.</summary>
    Redact = 2,

    /// <summary>Refuse the call (prompts) or withhold the answer (completions).</summary>
    Block = 3,
}

/// <summary>
/// Mode parsing.
/// </summary>
public static class InspectionModes
{
    /// <summary>
    /// Parses a mode name.
    /// </summary>
    /// <param name="value">Name (<c>sample</c>, <c>flag</c>, <c>redact</c>, <c>block</c>).</param>
    /// <returns>The mode.</returns>
    /// <exception cref="InvalidOperationException">On an unknown name.</exception>
    public static InspectionMode Parse(string value) =>
        Enum.TryParse<InspectionMode>(value, ignoreCase: true, out var mode) && Enum.IsDefined(mode) && !int.TryParse(value, out _)
            ? mode
            : throw new InvalidOperationException($"Unknown inspection mode '{value}'.");

    /// <summary>
    /// Returns the stricter of two modes.
    /// </summary>
    /// <param name="a">First.</param>
    /// <param name="b">Second, optional.</param>
    /// <returns>The stricter.</returns>
    public static InspectionMode Strictest(InspectionMode a, InspectionMode? b) => b is { } other && other > a ? other : a;
}

/// <summary>
/// prompt-inspection settings (prompt inspection).
/// </summary>
public sealed class PromptInspectionSettings
{
    /// <summary>Mode for sensitive-data findings. Redact by default, so detected data never reaches the provider unmasked.</summary>
    public string Mode { get; set; } = "redact";

    /// <summary>Detector packs; empty means <see cref="InspectionDefaults.Packs"/> plus the active profiles' packs.</summary>
    public List<string> Packs { get; set; } = [];

    /// <summary>Whether user and tool messages are scanned for prompt injection.</summary>
    public bool ScanInjection { get; set; } = true;

    /// <summary>Mode for prompt-injection findings.</summary>
    public string InjectionMode { get; set; } = "block";
}

/// <summary>
/// completion-inspection settings.
/// </summary>
public sealed class CompletionInspectionSettings
{
    /// <summary>Mode for sensitive-data findings in output text and tool-call arguments.</summary>
    public string Mode { get; set; } = "redact";

    /// <summary>Detector packs; empty means <see cref="InspectionDefaults.Packs"/> plus the active profiles' packs.</summary>
    public List<string> Packs { get; set; } = [];

    /// <summary>Streaming settings.</summary>
    public StreamingInspectionSettings Streaming { get; set; } = new();
}

/// <summary>
/// How streamed completions are inspected.
/// </summary>
public sealed class StreamingInspectionSettings
{
    /// <summary>Smallest window accepted: longer than any built-in detector match.</summary>
    public const int MinimumWindowChars = 128;

    /// <summary>Characters held back until inspected (never fewer than <see cref="MinimumWindowChars"/>).</summary>
    public int WindowChars { get; set; } = 512;
}

/// <summary>
/// Inspection defaults.
/// </summary>
public static class InspectionDefaults
{
    /// <summary>Packs run when a control names none: every built-in pack, so no industry is favoured.</summary>
    public static IReadOnlyList<string> Packs { get; } = ["payment-card", "financial-account", "health-record", "health-identifiers", "common-pii", "government-id"];
}

/// <summary>
/// Inspection policy and suppressions (<c>Inspection</c> section), as in the MCP gateway (ADR-0015), with a
/// <c>model</c> scope on suppressions.
/// </summary>
public sealed class LlmInspectionOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Inspection";

    /// <summary>Longest a suppression may run from the day it is loaded.</summary>
    public const int MaxSuppressionDays = 180;

    /// <summary>Minimum modes by tier and persona; agents can only raise the mode.</summary>
    public List<InspectionPolicyRow> Policy { get; set; } = [];

    /// <summary>Governed suppressions.</summary>
    public List<ModelSuppression> Suppressions { get; set; } = [];

    /// <summary>
    /// Content-safety rules added to the built-in ones in library mode (content-safety); the guardrail service has its own. A rule
    /// may define a new category, which content-safety then lists.
    /// </summary>
    public List<SafetyRuleSettings> SafetyRules { get; set; } = [];

    /// <summary>Largest text inspected in one call; more fails closed.</summary>
    public int MaxInspectedCharacters { get; set; } = 2_000_000;

    /// <summary>The guardrail service, with <c>Integrations:Guardrail: service</c>.</summary>
    public GuardrailServiceSettings Guardrail { get; set; } = new();
}

/// <summary>
/// A minimum mode for agents at or above a tier, optionally for one persona. Rows are cumulative.
/// </summary>
public sealed class InspectionPolicyRow
{
    /// <summary>Lowest risk tier the row applies to (1-4).</summary>
    public int Tier { get; set; }

    /// <summary>Persona the row is limited to; <c>null</c> for every persona.</summary>
    public string? Persona { get; set; }

    /// <summary>Minimum mode.</summary>
    public InspectionMode Mode { get; set; }
}

/// <summary>
/// A governed suppression of one finding kind for one model (ADR-0015 decision 4, ADR-0017 decision 7): an owner, a
/// reason and an expiry; an expired suppression is ignored. Prompt-injection blocks are never suppressed.
/// </summary>
public sealed class ModelSuppression
{
    /// <summary>Reference, e.g. <c>SUP-2026-003</c>.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Finding kind.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Catalog model key.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>Accountable person.</summary>
    public string Owner { get; set; } = string.Empty;

    /// <summary>Why the finding is a false positive here.</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>Last day the suppression applies.</summary>
    public DateOnly Expires { get; set; }
}

/// <summary>
/// The guardrail service endpoint.
/// </summary>
public sealed class GuardrailServiceSettings
{
    /// <summary>Inspect endpoint, e.g. <c>https://guardrail/v1/inspect</c>.</summary>
    public string? Endpoint { get; set; }

    /// <summary>Scope of the gateway's workload token for the service, e.g. <c>api://guardrail/.default</c>; required.</summary>
    public string? Scope { get; set; }

    /// <summary>Timeout; a slow guardrail is a finding.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(2);
}
