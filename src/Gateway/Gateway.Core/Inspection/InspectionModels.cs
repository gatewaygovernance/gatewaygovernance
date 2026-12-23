using Platform.Policy;

namespace Gateway.Core.Inspection;

/// <summary>
/// What the gateway does with a violation (a leak or an injection), ordered from least to most strict.
/// </summary>
public enum InspectionMode
{
    /// <summary>Inspect a sample of results; alert on violations; never block.</summary>
    Sample = 0,

    /// <summary>Inspect every result; forward it and alert on violations.</summary>
    Flag = 1,

    /// <summary>Mask violating spans and forward the rest.</summary>
    Redact = 2,

    /// <summary>Withhold the result.</summary>
    Block = 3,
}

/// <summary>
/// The overall outcome of inspecting one tool result.
/// </summary>
public enum InspectionOutcome
{
    /// <summary>No violation.</summary>
    Passed,

    /// <summary>Violations found in flag or sample mode; forwarded and alerted.</summary>
    Flagged,

    /// <summary>Violating spans masked; the rest forwarded.</summary>
    Redacted,

    /// <summary>Result withheld.</summary>
    Blocked,
}

/// <summary>
/// One piece of text from a tool result, inspected independently.
/// </summary>
/// <param name="Index">Segment number (stable within one result).</param>
/// <param name="Text">Text.</param>
public sealed record TextSegment(int Index, string Text);

/// <summary>
/// Everything an inspection hook sees. Hooks receive text only, never tokens.
/// </summary>
/// <param name="ToolName">Tool that produced the result.</param>
/// <param name="ToolMode">Per-tool mode override, if any (may only tighten profile defaults).</param>
/// <param name="Persona">Caller persona.</param>
/// <param name="GrantedDataClasses">Data classes the persona's grant allows for this tool.</param>
/// <param name="Segments">Text segments of the result.</param>
/// <param name="TraceId">Trace id (for correlation by external guardrails).</param>
/// <param name="Compliance">Active compliance settings (detector packs and their finding mappings).</param>
/// <param name="Sampled">Whether sample-mode checks run on this result.</param>
public sealed record InspectionRequest(
    string ToolName,
    InspectionMode? ToolMode,
    string? Persona,
    IReadOnlySet<string> GrantedDataClasses,
    IReadOnlyList<TextSegment> Segments,
    string TraceId,
    ComplianceSettingsDto Compliance,
    bool Sampled);

/// <summary>
/// A span a hook found. Content-free: the matched text itself is never recorded.
/// </summary>
/// <param name="Hook">Hook that found it (detector pack id, <c>prompt-injection</c>, guardrail name).</param>
/// <param name="Kind">Finding kind (e.g. <c>pan</c>, <c>ssn</c>, an injection rule id).</param>
/// <param name="Segment">Segment index.</param>
/// <param name="Start">Start offset within the segment.</param>
/// <param name="Length">Length.</param>
/// <param name="DataClasses">Data classes the finding reveals (empty when unclassified).</param>
/// <param name="Violation">Mode to apply when the finding is a violation; <c>null</c> when the data is permitted.</param>
public sealed record InspectionFinding(
    string Hook,
    string Kind,
    int Segment,
    int Start,
    int Length,
    IReadOnlyList<string> DataClasses,
    InspectionMode? Violation);

/// <summary>
/// The content-free record of one result's inspection, kept for audit and alerts.
/// </summary>
/// <param name="Outcome">Overall outcome.</param>
/// <param name="ObservedDataClasses">Data classes observed in the result (permitted or not).</param>
/// <param name="ViolationCounts">Violations by hook and kind (e.g. <c>payment-card/pan</c>).</param>
/// <param name="RedactedSpans">Number of masked spans.</param>
/// <param name="UninspectedItems">Content items that could not be inspected (binary).</param>
/// <param name="Sampled">Whether sample-mode checks ran on this result.</param>
public sealed record InspectionReport(
    InspectionOutcome Outcome,
    IReadOnlyList<string> ObservedDataClasses,
    IReadOnlyDictionary<string, int> ViolationCounts,
    int RedactedSpans,
    int UninspectedItems,
    bool Sampled)
{
    /// <summary>The report for a result with nothing to inspect or no findings.</summary>
    public static InspectionReport Clean { get; } = new(InspectionOutcome.Passed, [], new Dictionary<string, int>(), 0, 0, false);
}

/// <summary>
/// A response-path inspection step (MG-I04, result-inspection): sensitive-data detectors, the prompt-injection scanner and external
/// guardrails (D1) all implement this, so inspection is pluggable without touching the request path.
/// </summary>
public interface IInspectionHook
{
    /// <summary>Hook name, recorded on findings.</summary>
    string Name { get; }

    /// <summary>
    /// Inspects a result.
    /// </summary>
    /// <param name="request">Inspection input.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Findings (violations carry the mode to apply).</returns>
    Task<IReadOnlyList<InspectionFinding>> InspectAsync(InspectionRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Parsing of mode names used in policies and configuration.
/// </summary>
public static class InspectionModes
{
    /// <summary>
    /// Parses a mode name (case-insensitive).
    /// </summary>
    /// <param name="value">Mode name.</param>
    /// <returns>The mode.</returns>
    /// <exception cref="InvalidOperationException">For unknown names (configuration errors fail closed).</exception>
    public static InspectionMode Parse(string value) =>
        Enum.TryParse<InspectionMode>(value, ignoreCase: true, out var mode) && Enum.IsDefined(mode)
            ? mode
            : throw new InvalidOperationException($"Unknown inspection mode '{value}'.");

    /// <summary>
    /// Returns the stricter of two modes.
    /// </summary>
    /// <param name="a">First mode.</param>
    /// <param name="b">Second mode, if any.</param>
    /// <returns>The stricter mode.</returns>
    public static InspectionMode Strictest(InspectionMode a, InspectionMode? b) => b is { } other && other > a ? other : a;
}
