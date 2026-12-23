namespace Platform.Guardrail.Contract;

/// <summary>
/// Guardrail contract version 1 (ADR-0015 decision 1), served at <c>POST /v1/inspect</c>. A breaking change adds a v2
/// contract beside this one, so callers move independently. Requests carry text; replies are content-free.
/// </summary>
/// <param name="TraceId">Caller's trace id, echoed into logs.</param>
/// <param name="Segments">Text to inspect.</param>
/// <param name="Context">Who and what the text is for.</param>
/// <param name="Packs">Detector packs to run; <c>null</c> runs the service's configured defaults.</param>
/// <param name="ScanInjection">Whether to scan for prompt injection; <c>null</c> uses the service's default (on).</param>
/// <param name="SafetyCategories">Content-safety categories to score (GR-03); <c>null</c> or empty scores none. Additive.</param>
public sealed record GuardrailRequestV1(
    string TraceId,
    IReadOnlyList<GuardrailSegmentV1> Segments,
    GuardrailContextV1? Context = null,
    IReadOnlyList<string>? Packs = null,
    bool? ScanInjection = null,
    IReadOnlyList<string>? SafetyCategories = null);

/// <summary>
/// One text segment.
/// </summary>
/// <param name="Index">Caller's segment index, echoed in findings.</param>
/// <param name="Text">Text.</param>
public sealed record GuardrailSegmentV1(int Index, string Text);

/// <summary>
/// Context for policy decisions; never used to look anything up.
/// </summary>
/// <param name="Agent">Agent key.</param>
/// <param name="Persona">Caller persona.</param>
/// <param name="Tool">Tool or capability.</param>
/// <param name="RiskTier">Agent risk tier.</param>
/// <param name="Hook">Inspection hook (<c>llm.prompt</c>, <c>llm.completion</c>); additive, older services ignore it.</param>
/// <param name="Model">Catalog model key, for LLM hooks; additive.</param>
public sealed record GuardrailContextV1(string? Agent = null, string? Persona = null, string? Tool = null, int? RiskTier = null, string? Hook = null, string? Model = null);

/// <summary>
/// The verdict.
/// </summary>
/// <param name="Findings">What was found.</param>
/// <param name="UnknownPacks">Requested packs this guardrail does not have; callers treat any as a failure.</param>
/// <param name="UnknownCategories">
/// Requested content-safety categories this guardrail cannot score; callers treat any as a failure. Always set by a
/// guardrail that supports content safety, so <c>null</c> from a service that was asked for categories means the
/// service predates them and nothing was scored. Additive.
/// </param>
public sealed record GuardrailVerdictV1(IReadOnlyList<GuardrailFindingV1> Findings, IReadOnlyList<string> UnknownPacks, IReadOnlyList<string>? UnknownCategories = null);

/// <summary>
/// One finding, content-free.
/// </summary>
/// <param name="Source">What found it: a pack id, <c>prompt-injection</c>, <c>entity-recognition</c> or <c>content-safety</c>.</param>
/// <param name="Kind">Finding kind.</param>
/// <param name="Segment">Segment index.</param>
/// <param name="Start">Start offset in the segment.</param>
/// <param name="Length">Length.</param>
/// <param name="Action">Action the guardrail asks for: <c>sample</c>, <c>flag</c>, <c>redact</c> or <c>block</c>.</param>
/// <param name="Score">
/// For content-safety findings (kind = category), the category's score in the segment from 0 to 1; the caller compares
/// it with its threshold and does not act on <paramref name="Action"/>. Additive.
/// </param>
public sealed record GuardrailFindingV1(string Source, string Kind, int Segment, int Start, int Length, string Action, double? Score = null);
