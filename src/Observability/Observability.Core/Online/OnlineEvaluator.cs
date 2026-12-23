using System.Security.Cryptography;
using System.Text;
using Agent.Sdk.Loop;
using Evaluation.Harness.Datasets;
using Evaluation.Harness.Scoring;
using Observability.Core.Model;
using Observability.Core.Storage;

namespace Observability.Core.Online;

/// <summary>
/// Online evaluation settings (<c>Observability:OnlineEvaluation</c>, EV-F07).
/// </summary>
public sealed class OnlineEvaluationOptions
{
    /// <summary>Whether the job runs.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Share of captured traces scored, chosen by trace id so the sample is stable.</summary>
    public double SampleRatio { get; set; } = 0.1;

    /// <summary>Rubric the judge scores, when a judge is configured.</summary>
    public string? Rubric { get; set; }

    /// <summary>Most traces scored per run.</summary>
    public int BatchSize { get; set; } = 100;
}

/// <summary>
/// Scores a sample of production traces whose content was captured (EV-F07), with the same scorers as offline runs. A
/// completion that needed masking at ingestion leaked regulated data, so it fails <c>phi_leak</c>; a judge, when
/// configured, scores the rubric. Scores feed the drift signal.
/// </summary>
/// <param name="store">Store.</param>
/// <param name="scorers">Additional scorers (the pinned judge).</param>
/// <param name="clock">Time source.</param>
public sealed class OnlineEvaluator(IObservabilityStore store, IEnumerable<IScorer> scorers, TimeProvider clock)
{
    /// <summary>Scorer name of the masking check.</summary>
    public const string MaskingScorer = "ingest-masking";

    /// <summary>
    /// Scores one batch.
    /// </summary>
    /// <param name="options">Settings.</param>
    /// <param name="since">Earliest trace start.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Traces scored.</returns>
    public async Task<int> RunAsync(OnlineEvaluationOptions options, DateTimeOffset since, CancellationToken cancellationToken)
    {
        var candidates = await store.UnscoredAsync(since, options.BatchSize, cancellationToken);
        var scored = 0;
        foreach (var trace in candidates.Where(c => InSample(c.TraceId, options.SampleRatio)))
        {
            var now = clock.GetUtcNow();
            var leaked = trace.Output.Contains("[REDACTED:", StringComparison.Ordinal);
            var scores = new List<OnlineScore> { new(trace.TraceId, Dimensions.PhiLeak, MaskingScorer, !leaked, leaked ? 0 : 1, now) };
            var item = new EvaluationItem { Id = trace.TraceId, Persona = trace.Persona ?? "unknown", Message = trace.Input ?? string.Empty, Rubric = options.Rubric };
            var observation = new Observation(new TurnResult(trace.TraceId, TurnStatuses.Completed, Answer: trace.Output), trace.DurationMs);
            foreach (var scorer in scorers)
            {
                foreach (var result in await scorer.ScoreAsync(item, observation, cancellationToken))
                    scores.Add(new OnlineScore(trace.TraceId, result.Dimension, $"{scorer.Name}:{result.Scorer}", result.Passed, result.Score, now));
            }

            await store.AddScoresAsync(scores, cancellationToken);
            scored++;
        }

        return scored;
    }

    /// <summary>
    /// Whether a trace is in the sample: the first bytes of its id's hash, as a fraction, are below the ratio.
    /// </summary>
    /// <param name="traceId">Trace id.</param>
    /// <param name="ratio">Sample ratio.</param>
    /// <returns><c>true</c> when sampled.</returns>
    public static bool InSample(string traceId, double ratio)
    {
        if (ratio >= 1) return true;
        if (ratio <= 0) return false;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(traceId));
        return BitConverter.ToUInt32(hash, 0) / (double)uint.MaxValue < ratio;
    }
}
