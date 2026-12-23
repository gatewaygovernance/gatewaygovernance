using Evaluation.Harness.Running;
using Evaluation.Harness.Scoring;
using Observability.Core.Export;
using Observability.Core.Model;
using Observability.Core.Replay;
using Platform.Observability.Logging;

namespace Observability.Api.Replay;

/// <summary>
/// Replays one production trace through the evaluation harness (OB-F15): the trace becomes the same item an
/// export would produce, and the harness runs it as one turn on the target deployment's own API, as the harness
/// identity for the trace's persona, and scores it against what the original did.
/// </summary>
/// <param name="http">HTTP clients, one per target.</param>
/// <param name="scorers">Additional scorers (the pinned judge, when configured).</param>
/// <param name="redactor">Masks the replayed answer before it is stored.</param>
/// <param name="clock">Time source.</param>
public sealed class TraceReplayer(IHttpClientFactory http, IEnumerable<IScorer> scorers, LogRedactor redactor, TimeProvider clock)
{
    /// <summary>
    /// The HTTP client name of a target.
    /// </summary>
    /// <param name="target">Target name.</param>
    /// <returns>Client name.</returns>
    public static string ClientName(string target) => $"replay:{target}";

    /// <summary>
    /// Replays a trace.
    /// </summary>
    /// <param name="trace">Original trace.</param>
    /// <param name="content">Its captured content.</param>
    /// <param name="name">Target name.</param>
    /// <param name="target">Target.</param>
    /// <param name="requestedBy">Who asked.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The replay and its masked answer.</returns>
    public async Task<(ReplayRecord Replay, string? Answer)> ReplayAsync(
        TraceDetail trace, IReadOnlyList<SpanContentView> content, string name, ReplayTarget target, string requestedBy, CancellationToken cancellationToken)
    {
        var item = TraceExport.Candidate(trace, content) with { Id = $"replay-{trace.Trace.TraceId}" };
        var runner = new EvaluationRunner(http.CreateClient(ClientName(name)), new FileHarnessTokens(target.Tokens), [new DeterministicScorer(), .. scorers]);
        var (outcome, turn) = await runner.RunItemAsync(item, cancellationToken);
        var replay = new ReplayRecord(
            Guid.NewGuid(), trace.Trace.TraceId, target.AgentId, name, target.Label, turn?.TraceId, ReplaySide.FromTrace(trace), ReplaySide.FromOutcome(outcome, turn),
            outcome.Scores, outcome.Error, requestedBy, clock.GetUtcNow());
        return (replay, redactor.Redact(turn?.Answer));
    }
}
