namespace Observability.Core.Model;

/// <summary>
/// Span kinds of the agent-layer trace model (OB-F01), derived from the OpenTelemetry GenAI operation and span names.
/// </summary>
public static class SpanKinds
{
    /// <summary>An agent invocation (<c>invoke_agent</c>).</summary>
    public const string Agent = "agent";

    /// <summary>A model call.</summary>
    public const string Llm = "llm";

    /// <summary>A tool call.</summary>
    public const string Tool = "tool";

    /// <summary>A retrieval or embedding call.</summary>
    public const string Retrieval = "retrieval";

    /// <summary>A guardrail inspection.</summary>
    public const string Guardrail = "guardrail";

    /// <summary>A handoff to a person, with its reason code (OB-F14).</summary>
    public const string HumanHandoff = "human_handoff";

    /// <summary>Anything else.</summary>
    public const string Internal = "internal";
}

/// <summary>
/// How far a span's identity claims are trusted (ADR-0023 decision 2).
/// </summary>
public static class SourceTrust
{
    /// <summary>Resource attribute the platform collector overwrites on every span it forwards.</summary>
    public const string Attribute = "gatewaygovernance.source.trust";

    /// <summary>A platform component (gateway, guardrail, registry): its agent, persona and subject are verified.</summary>
    public const string Platform = "platform";

    /// <summary>An agent or MCP server: its claims are kept but unverified.</summary>
    public const string Workload = "workload";
}

/// <summary>
/// Retention classes (OB-O04, CP-O02).
/// </summary>
public static class RetentionClasses
{
    /// <summary>Data access, denials, failures, guardrail blocks and handoffs: kept at least six years.</summary>
    public const string Audit = "audit";

    /// <summary>Everything else: kept for debugging.</summary>
    public const string Debug = "debug";
}

/// <summary>
/// One stored span: typed columns for every dimension the control plane queries, the remaining allowed attributes,
/// and captured content only where policy allows it.
/// </summary>
public sealed record SpanRecord
{
    /// <summary>Trace id (32 hex).</summary>
    public required string TraceId { get; init; }

    /// <summary>Span id (16 hex).</summary>
    public required string SpanId { get; init; }

    /// <summary>Parent span id, if any.</summary>
    public string? ParentSpanId { get; init; }

    /// <summary>Span name.</summary>
    public required string Name { get; init; }

    /// <summary>Kind (<see cref="SpanKinds"/>).</summary>
    public required string Kind { get; init; }

    /// <summary>Emitting service (<c>service.name</c>).</summary>
    public required string Service { get; init; }

    /// <summary>Trust (<see cref="SourceTrust"/>).</summary>
    public required string Trust { get; init; }

    /// <summary>Start time.</summary>
    public DateTimeOffset StartTime { get; init; }

    /// <summary>Duration in milliseconds.</summary>
    public double DurationMs { get; init; }

    /// <summary>Whether the span ended in error.</summary>
    public bool IsError { get; init; }

    /// <summary>Masked status message.</summary>
    public string? StatusMessage { get; init; }

    /// <summary>Agent id the span claims.</summary>
    public Guid? AgentId { get; init; }

    /// <summary>Agent key the span claims.</summary>
    public string? AgentKey { get; init; }

    /// <summary>Environment.</summary>
    public string? Environment { get; init; }

    /// <summary>Persona.</summary>
    public string? Persona { get; init; }

    /// <summary>Session: the MCP session hash or the agent's conversation id.</summary>
    public string? SessionId { get; init; }

    /// <summary>Pseudonymous human subject.</summary>
    public string? SubjectPseudonym { get; init; }

    /// <summary>GenAI operation.</summary>
    public string? Operation { get; init; }

    /// <summary>Model provider.</summary>
    public string? Provider { get; init; }

    /// <summary>Requested model.</summary>
    public string? Model { get; init; }

    /// <summary>Pinned model version.</summary>
    public string? ModelVersion { get; init; }

    /// <summary>Model the provider reported.</summary>
    public string? ResponseModel { get; init; }

    /// <summary>Prompt version.</summary>
    public string? PromptVersion { get; init; }

    /// <summary>Tool.</summary>
    public string? Tool { get; init; }

    /// <summary>MCP server key.</summary>
    public string? Server { get; init; }

    /// <summary>MCP server version.</summary>
    public string? ServerVersion { get; init; }

    /// <summary>Input tokens.</summary>
    public long? InputTokens { get; init; }

    /// <summary>Output tokens.</summary>
    public long? OutputTokens { get; init; }

    /// <summary>Cached input tokens.</summary>
    public long? CachedTokens { get; init; }

    /// <summary>Cost.</summary>
    public decimal? Cost { get; init; }

    /// <summary>Cost currency.</summary>
    public string? Currency { get; init; }

    /// <summary>First finish reason.</summary>
    public string? FinishReason { get; init; }

    /// <summary>Whether a provider fallback served the call.</summary>
    public bool Fallback { get; init; }

    /// <summary>Whether cached input served part of the call.</summary>
    public bool CacheHit { get; init; }

    /// <summary>Time to first token in milliseconds.</summary>
    public double? TtftMs { get; init; }

    /// <summary>Time in the upstream in milliseconds.</summary>
    public double? UpstreamMs { get; init; }

    /// <summary>Time in the gateway in milliseconds.</summary>
    public double? GatewayMs { get; init; }

    /// <summary>Gateway decision.</summary>
    public string? Decision { get; init; }

    /// <summary>Decision or refusal reason code.</summary>
    public string? Reason { get; init; }

    /// <summary>Outcome class (authorization, validation, upstream, rate_limit).</summary>
    public string? OutcomeClass { get; init; }

    /// <summary>Guardrail inspection outcome.</summary>
    public string? InspectionOutcome { get; init; }

    /// <summary>Human-handoff reason code.</summary>
    public string? HandoffTrigger { get; init; }

    /// <summary>Data classes touched.</summary>
    public IReadOnlyList<string> DataClasses { get; init; } = [];

    /// <summary>Remaining allowed attributes, masked.</summary>
    public IReadOnlyDictionary<string, string> Attributes { get; init; } = new Dictionary<string, string>();

    /// <summary>Captured prompt, masked; only where policy allows (OB-F05).</summary>
    public string? ContentInput { get; init; }

    /// <summary>Captured completion, masked; only where policy allows (OB-F05).</summary>
    public string? ContentOutput { get; init; }

    /// <summary>Retention class (<see cref="RetentionClasses"/>).</summary>
    public required string RetentionClass { get; init; }

    /// <summary>When the span is deleted.</summary>
    public DateTimeOffset ExpiresAt { get; init; }

    /// <summary>When captured content is cleared.</summary>
    public DateTimeOffset? ContentExpiresAt { get; init; }

    /// <summary>Whether the span counts as a guardrail block.</summary>
    public bool IsGuardrailBlock => InspectionOutcome is { } outcome && Blocks.Contains(outcome);

    /// <summary>Whether the span has captured content.</summary>
    public bool HasContent => ContentInput is not null || ContentOutput is not null;

    private static readonly HashSet<string> Blocks = new(StringComparer.OrdinalIgnoreCase) { "block", "blocked", "deny", "denied" };
}

/// <summary>
/// Who a trace belongs to (OB-F04): taken from its platform spans when it has any, else from its spans' own claims.
/// </summary>
/// <param name="TraceId">Trace id.</param>
/// <param name="AgentId">Agent id.</param>
/// <param name="AgentKey">Agent key.</param>
/// <param name="Verified">Whether a platform span established the agent.</param>
/// <param name="Environment">Environment.</param>
/// <param name="Persona">Persona.</param>
/// <param name="SessionId">Session.</param>
/// <param name="SubjectPseudonym">Pseudonymous subject.</param>
/// <param name="StartedAt">Earliest span start.</param>
/// <param name="EndedAt">Latest span end.</param>
/// <param name="ExpiresAt">Latest span expiry.</param>
public sealed record TraceSummary(
    string TraceId,
    Guid? AgentId,
    string? AgentKey,
    bool Verified,
    string? Environment,
    string? Persona,
    string? SessionId,
    string? SubjectPseudonym,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    DateTimeOffset ExpiresAt)
{
    /// <summary>
    /// Summarizes one batch's spans per trace.
    /// </summary>
    /// <param name="spans">Spans.</param>
    /// <returns>One summary per trace.</returns>
    public static IReadOnlyList<TraceSummary> From(IEnumerable<SpanRecord> spans) =>
        spans.GroupBy(s => s.TraceId).Select(trace =>
        {
            var list = trace.ToList();
            var platform = list.FirstOrDefault(s => s.Trust == SourceTrust.Platform && s.AgentId is not null);
            var claim = platform ?? list.FirstOrDefault(s => s.AgentId is not null || s.AgentKey is not null);
            string? First(Func<SpanRecord, string?> field) =>
                (platform is null ? null : list.Where(s => s.Trust == SourceTrust.Platform).Select(field).FirstOrDefault(v => v is not null))
                ?? list.Select(field).FirstOrDefault(v => v is not null);
            return new TraceSummary(
                trace.Key,
                claim?.AgentId,
                list.Select(s => s.AgentKey).FirstOrDefault(k => k is not null),
                platform is not null,
                First(s => s.Environment),
                First(s => s.Persona),
                list.Select(s => s.SessionId).FirstOrDefault(v => v is not null),
                First(s => s.SubjectPseudonym),
                list.Min(s => s.StartTime),
                list.Max(s => s.StartTime.AddMilliseconds(s.DurationMs)),
                list.Max(s => s.ExpiresAt));
        }).ToList();
}
