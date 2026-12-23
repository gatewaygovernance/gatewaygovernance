namespace Observability.Core.Model;

/// <summary>
/// A trace search (OB-F11): every set field must match. Span-level fields match when any span of the trace has them.
/// </summary>
public sealed record TraceFilter
{
    /// <summary>Agents the caller may see; <c>null</c> for every agent.</summary>
    public IReadOnlySet<Guid>? Scope { get; init; }

    /// <summary>Agent.</summary>
    public Guid? AgentId { get; init; }

    /// <summary>Persona.</summary>
    public string? Persona { get; init; }

    /// <summary>Session.</summary>
    public string? SessionId { get; init; }

    /// <summary>Pseudonymous subject.</summary>
    public string? Subject { get; init; }

    /// <summary>Environment.</summary>
    public string? Environment { get; init; }

    /// <summary>Model, model version or response model.</summary>
    public string? Model { get; init; }

    /// <summary>Prompt version.</summary>
    public string? PromptVersion { get; init; }

    /// <summary>Tool.</summary>
    public string? Tool { get; init; }

    /// <summary>MCP server.</summary>
    public string? Server { get; init; }

    /// <summary>Span kind.</summary>
    public string? Kind { get; init; }

    /// <summary>Decision.</summary>
    public string? Decision { get; init; }

    /// <summary>Reason code.</summary>
    public string? Reason { get; init; }

    /// <summary>Outcome class.</summary>
    public string? OutcomeClass { get; init; }

    /// <summary>Guardrail inspection outcome.</summary>
    public string? Inspection { get; init; }

    /// <summary>Only traces with (or without) an error span.</summary>
    public bool? Error { get; init; }

    /// <summary>An allowed attribute name to match with <see cref="AttributeValue"/>.</summary>
    public string? AttributeKey { get; init; }

    /// <summary>The attribute's value.</summary>
    public string? AttributeValue { get; init; }

    /// <summary>Earliest start.</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Latest start.</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>Most traces returned (1 to 500).</summary>
    public int Limit { get; init; } = 50;
}

/// <summary>
/// Feedback on a trace (OB-F13, CP-F06).
/// </summary>
/// <param name="Id">Feedback id.</param>
/// <param name="TraceId">Trace.</param>
/// <param name="SpanId">Span, when the feedback is about one step.</param>
/// <param name="Kind"><c>rating</c>, <c>flag</c> or <c>comment</c>.</param>
/// <param name="Rating">Rating 1 to 5, for a rating.</param>
/// <param name="Comment">Masked comment.</param>
/// <param name="Author">Who gave it (token subject).</param>
/// <param name="CreatedAt">When.</param>
public sealed record TraceFeedback(Guid Id, string TraceId, string? SpanId, string Kind, int? Rating, string? Comment, string Author, DateTimeOffset CreatedAt)
{
    /// <summary>Feedback kinds.</summary>
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.Ordinal) { "rating", "flag", "comment" };
}

/// <summary>
/// Feedback to attach to a trace.
/// </summary>
/// <param name="Kind"><c>rating</c>, <c>flag</c> or <c>comment</c>.</param>
/// <param name="Rating">1 to 5, for a rating.</param>
/// <param name="Comment">Comment (masked before storage).</param>
/// <param name="SpanId">Span, when the feedback is about one step.</param>
public sealed record FeedbackRequest(string Kind, int? Rating = null, string? Comment = null, string? SpanId = null);

/// <summary>
/// An online evaluation score on a production trace (EV-F07).
/// </summary>
/// <param name="TraceId">Trace.</param>
/// <param name="Dimension">Evaluation dimension.</param>
/// <param name="Scorer">Scorer.</param>
/// <param name="Passed">Whether it passed.</param>
/// <param name="Score">Score 0 to 1.</param>
/// <param name="ScoredAt">When.</param>
public sealed record OnlineScore(string TraceId, string Dimension, string Scorer, bool Passed, double Score, DateTimeOffset ScoredAt);

/// <summary>
/// One agent invoking another inside a trace (OB-F12).
/// </summary>
/// <param name="FromSpanId">The calling agent's span.</param>
/// <param name="ToSpanId">The called agent's span.</param>
/// <param name="FromAgent">Calling agent key or service.</param>
/// <param name="ToAgent">Called agent key or service.</param>
public sealed record AgentHandoff(string FromSpanId, string ToSpanId, string FromAgent, string ToAgent);

/// <summary>
/// A trace with its spans (without content), feedback, scores and agent handoffs.
/// </summary>
/// <param name="Trace">Summary.</param>
/// <param name="Spans">Spans, content removed.</param>
/// <param name="Feedback">Feedback.</param>
/// <param name="Scores">Online scores.</param>
/// <param name="AgentHandoffs">Agent-to-agent handoffs.</param>
public sealed record TraceDetail(TraceSummary Trace, IReadOnlyList<SpanRecord> Spans, IReadOnlyList<TraceFeedback> Feedback, IReadOnlyList<OnlineScore> Scores, IReadOnlyList<AgentHandoff> AgentHandoffs)
{
    /// <summary>
    /// Finds agent spans nested under another agent's span.
    /// </summary>
    /// <param name="spans">Spans of one trace.</param>
    /// <returns>Handoffs.</returns>
    public static IReadOnlyList<AgentHandoff> FindAgentHandoffs(IReadOnlyList<SpanRecord> spans)
    {
        var byId = spans.ToDictionary(s => s.SpanId);
        string Who(SpanRecord s) => s.AgentKey ?? s.Service;
        var handoffs = new List<AgentHandoff>();
        foreach (var span in spans.Where(s => s.Kind == SpanKinds.Agent))
        {
            var parent = span.ParentSpanId;
            while (parent is not null && byId.TryGetValue(parent, out var ancestor))
            {
                if (ancestor.Kind == SpanKinds.Agent)
                {
                    if (Who(ancestor) != Who(span)) handoffs.Add(new AgentHandoff(ancestor.SpanId, span.SpanId, Who(ancestor), Who(span)));
                    break;
                }

                parent = ancestor.ParentSpanId;
            }
        }

        return handoffs;
    }
}

/// <summary>
/// Captured content of one span, for the content role only.
/// </summary>
/// <param name="SpanId">Span.</param>
/// <param name="Name">Span name.</param>
/// <param name="Input">Masked prompt.</param>
/// <param name="Output">Masked completion.</param>
public sealed record SpanContentView(string SpanId, string Name, string? Input, string? Output);

/// <summary>
/// Raw counts behind an agent's signals over a window.
/// </summary>
/// <param name="Traces">Traces.</param>
/// <param name="ErrorTraces">Traces with an error span.</param>
/// <param name="P50Ms">Median trace duration.</param>
/// <param name="P95Ms">95th percentile.</param>
/// <param name="P99Ms">99th percentile.</param>
/// <param name="Spans">Spans.</param>
/// <param name="LlmCalls">Platform model calls.</param>
/// <param name="ToolCalls">Platform tool calls.</param>
/// <param name="ToolFailures">Tool calls denied or failed.</param>
/// <param name="Inspected">Calls with a guardrail outcome.</param>
/// <param name="GuardrailBlocks">Calls the guardrail blocked.</param>
/// <param name="Fallbacks">Model calls served by a fallback.</param>
/// <param name="CacheHits">Model calls served partly from cache.</param>
/// <param name="RateLimited">Spans refused by a rate limit.</param>
/// <param name="HandoffTraces">Traces with a human handoff.</param>
/// <param name="InputTokens">Input tokens.</param>
/// <param name="OutputTokens">Output tokens.</param>
/// <param name="Cost">Model cost.</param>
public sealed record SignalCounts(
    long Traces,
    long ErrorTraces,
    double? P50Ms,
    double? P95Ms,
    double? P99Ms,
    long Spans,
    long LlmCalls,
    long ToolCalls,
    long ToolFailures,
    long Inspected,
    long GuardrailBlocks,
    long Fallbacks,
    long CacheHits,
    long RateLimited,
    long HandoffTraces,
    long InputTokens,
    long OutputTokens,
    decimal Cost);

/// <summary>
/// What drift detection compares between two windows (OB-F07).
/// </summary>
/// <param name="Tools">Tool calls per tool.</param>
/// <param name="Finishes">Model calls per finish reason, and turns per refusal reason.</param>
/// <param name="MeanOutputTokens">Mean output tokens per model call.</param>
/// <param name="Inspected">Calls with a guardrail outcome.</param>
/// <param name="GuardrailBlocks">Calls blocked.</param>
/// <param name="Models">Response models and model versions seen.</param>
/// <param name="EvaluationPassRate">Online evaluation pass rate.</param>
/// <param name="Evaluations">Online scores.</param>
public sealed record WindowProfile(
    IReadOnlyDictionary<string, long> Tools,
    IReadOnlyDictionary<string, long> Finishes,
    double? MeanOutputTokens,
    long Inspected,
    long GuardrailBlocks,
    IReadOnlySet<string> Models,
    double? EvaluationPassRate,
    long Evaluations);

/// <summary>
/// Spend behind an agent's cost report (OB-F08).
/// </summary>
/// <param name="MonthToDate">Spend since the start of the month.</param>
/// <param name="LastSevenDays">Spend over the last seven days.</param>
/// <param name="ByPersona">Spend per persona.</param>
/// <param name="ByModel">Spend per model.</param>
/// <param name="ByTool">Spend per tool, each trace's spend split evenly across its tools.</param>
public sealed record CostData(
    decimal MonthToDate,
    decimal LastSevenDays,
    IReadOnlyDictionary<string, decimal> ByPersona,
    IReadOnlyDictionary<string, decimal> ByModel,
    IReadOnlyDictionary<string, decimal> ByTool);

/// <summary>
/// One agent's totals over a window, for roll-ups (OB-F09).
/// </summary>
/// <param name="AgentId">Agent.</param>
/// <param name="Traces">Traces.</param>
/// <param name="ErrorTraces">Traces with an error.</param>
/// <param name="GuardrailBlocks">Guardrail blocks.</param>
/// <param name="HandoffTraces">Traces with a human handoff.</param>
/// <param name="Cost">Model cost.</param>
public sealed record AgentTotals(Guid AgentId, long Traces, long ErrorTraces, long GuardrailBlocks, long HandoffTraces, decimal Cost);

/// <summary>
/// Stored size of one agent's spans (OB-O04).
/// </summary>
/// <param name="AgentId">Agent, or <c>null</c> for unattributed traces.</param>
/// <param name="Spans">Spans.</param>
/// <param name="Bytes">Stored bytes.</param>
public sealed record AgentStorage(Guid? AgentId, long Spans, long Bytes);

/// <summary>
/// A trace whose content was captured and not yet scored online.
/// </summary>
/// <param name="TraceId">Trace.</param>
/// <param name="AgentId">Agent.</param>
/// <param name="Persona">Persona.</param>
/// <param name="Input">Masked prompt of the last model call.</param>
/// <param name="Output">Masked completion of the last model call.</param>
/// <param name="DurationMs">Trace duration.</param>
public sealed record CapturedTrace(string TraceId, Guid? AgentId, string? Persona, string? Input, string Output, double DurationMs);

/// <summary>
/// What a purge removed (OB-O04).
/// </summary>
/// <param name="Spans">Spans deleted.</param>
/// <param name="ContentCleared">Spans whose content was cleared.</param>
/// <param name="Traces">Traces deleted.</param>
public sealed record PurgeResult(long Spans, long ContentCleared, long Traces);
