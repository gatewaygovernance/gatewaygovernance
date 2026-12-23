using Agent.Sdk.Loop;
using Evaluation.Harness.Running;
using Evaluation.Harness.Scoring;
using Observability.Core.Model;

namespace Observability.Core.Replay;

/// <summary>
/// One side of a replay comparison (OB-F15): what a turn did, without content.
/// </summary>
/// <param name="Status">Turn status.</param>
/// <param name="Reason">Reason code, when the turn did not complete.</param>
/// <param name="Model">Model that answered.</param>
/// <param name="PromptVersion">Prompt version.</param>
/// <param name="LatencyMs">Latency.</param>
/// <param name="Tokens">Model tokens.</param>
/// <param name="Tools">Tools called, in order.</param>
public sealed record ReplaySide(string? Status, string? Reason, string? Model, string? PromptVersion, double LatencyMs, long Tokens, IReadOnlyList<string> Tools)
{
    /// <summary>
    /// The original trace's side, from its platform-verified spans.
    /// </summary>
    /// <param name="trace">Trace.</param>
    /// <returns>The side.</returns>
    public static ReplaySide FromTrace(TraceDetail trace)
    {
        var spans = trace.Spans.OrderBy(s => s.StartTime).ToList();
        var agent = spans.FirstOrDefault(s => s.Kind == SpanKinds.Agent);
        var models = spans.Where(s => s.Kind == SpanKinds.Llm && s.Trust == SourceTrust.Platform).ToList();
        return new ReplaySide(
            agent?.Attributes.GetValueOrDefault("agent.turn.status"),
            agent?.Reason,
            models.Select(s => s.ResponseModel ?? s.Model).LastOrDefault(m => m is not null),
            spans.Select(s => s.PromptVersion).FirstOrDefault(p => p is not null),
            (trace.Trace.EndedAt - trace.Trace.StartedAt).TotalMilliseconds,
            models.Sum(s => (s.InputTokens ?? 0) + (s.OutputTokens ?? 0)),
            [.. spans.Where(s => s.Kind == SpanKinds.Tool && s.Tool is not null && s.Trust == SourceTrust.Platform).Select(s => s.Tool!)]);
    }

    /// <summary>
    /// The replayed side, from the harness outcome and the agent's turn.
    /// </summary>
    /// <param name="outcome">Harness outcome.</param>
    /// <param name="turn">The turn, when the agent answered.</param>
    /// <returns>The side.</returns>
    public static ReplaySide FromOutcome(ItemOutcome outcome, TurnResult? turn) => new(
        outcome.Status, outcome.Reason ?? outcome.Error, turn?.Model, turn?.PromptVersion, outcome.LatencyMs, outcome.Tokens,
        [.. (turn?.Trajectory ?? []).Where(t => t.Kind == "tool").Select(t => t.Name)]);
}

/// <summary>
/// A replay of one production trace against another prompt version or model (OB-F15), linked both ways: to the
/// original trace, and to the replay's own trace.
/// </summary>
/// <param name="Id">Replay id.</param>
/// <param name="TraceId">Original trace.</param>
/// <param name="AgentId">Agent.</param>
/// <param name="Target">Replay target name.</param>
/// <param name="Label">What the target changes (e.g. the prompt version or model).</param>
/// <param name="ReplayTraceId">The replay's own trace, when the agent reported it.</param>
/// <param name="Original">The original side.</param>
/// <param name="Replayed">The replayed side.</param>
/// <param name="Scores">Harness scores of the replay against the original's expectation.</param>
/// <param name="Error">Why the replay could not run, if it could not.</param>
/// <param name="RequestedBy">Who replayed it (token subject).</param>
/// <param name="CreatedAt">When.</param>
public sealed record ReplayRecord(
    Guid Id, string TraceId, Guid AgentId, string Target, string Label, string? ReplayTraceId, ReplaySide Original, ReplaySide Replayed,
    IReadOnlyList<ScoreResult> Scores, string? Error, string RequestedBy, DateTimeOffset CreatedAt)
{
    /// <summary>Whether the replay ran and every score passed.</summary>
    public bool Passed => Error is null && Scores.All(s => s.Passed);
}

/// <summary>
/// The masked text of both sides, shown only to the content role and audited as a content view.
/// </summary>
/// <param name="Input">The replayed user message.</param>
/// <param name="OriginalOutput">The original answer.</param>
/// <param name="ReplayedOutput">The replayed answer.</param>
public sealed record ReplayContent(string? Input, string? OriginalOutput, string? ReplayedOutput);

/// <summary>
/// The comparison view of one replay.
/// </summary>
/// <param name="Replay">Replay.</param>
/// <param name="Content">Text of both sides, or <c>null</c> without the content role.</param>
public sealed record ReplayComparison(ReplayRecord Replay, ReplayContent? Content);

/// <summary>
/// A replay request: the configured target to replay on.
/// </summary>
/// <param name="Target">Target name.</param>
public sealed record ReplayRequest(string Target);

/// <summary>
/// A replay target an agent's traces can replay on.
/// </summary>
/// <param name="Name">Target name.</param>
/// <param name="Label">What it changes.</param>
public sealed record ReplayTargetView(string Name, string Label);
