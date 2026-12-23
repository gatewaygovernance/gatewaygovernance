using System.Text.Json;
using Evaluation.Harness.Datasets;
using Evaluation.Harness.Running;
using Platform.Observability.Logging;

namespace Evaluation.Harness.Reporting;

/// <summary>
/// One item waiting for, or given, a human review (EV-F11).
/// </summary>
/// <param name="RunId">Run.</param>
/// <param name="Item">Item id.</param>
/// <param name="TraceId">Trace of the turn, where the reviewer reads the full exchange under access control.</param>
/// <param name="Reviewer">Who reviewed it.</param>
/// <param name="Decision"><c>pass</c> or <c>fail</c>.</param>
/// <param name="ReviewedAt">When.</param>
/// <param name="Note">Reviewer note.</param>
public sealed record ReviewEntry(string RunId, string Item, string? TraceId, string? Reviewer = null, string? Decision = null, DateTimeOffset? ReviewedAt = null, string? Note = null);

/// <summary>
/// The human review queue (EV-F11) and dataset growth from production (EV-F15).
/// </summary>
public static class HumanReview
{
    /// <summary>
    /// Samples a run's high-risk items for review: every high-risk item that failed, plus a share of those that passed.
    /// </summary>
    /// <param name="result">Run result.</param>
    /// <param name="passedShare">Share of passing high-risk items sampled (0 to 1).</param>
    /// <param name="seed">Sampling seed, so a queue can be reproduced.</param>
    /// <returns>Queue entries.</returns>
    public static IReadOnlyList<ReviewEntry> Sample(RunResult result, double passedShare = 0.2, int seed = 7)
    {
        var random = new Random(seed);
        return [.. result.Items.Where(i => i.HighRisk && (!i.Passed || random.NextDouble() < passedShare)).Select(i => new ReviewEntry(result.RunId, i.Item, i.TraceId))];
    }

    /// <summary>
    /// Records a reviewer's decision, with their identity and the time.
    /// </summary>
    /// <param name="queue">Queue file.</param>
    /// <param name="item">Item id.</param>
    /// <param name="reviewer">Reviewer.</param>
    /// <param name="decision"><c>pass</c> or <c>fail</c>.</param>
    /// <param name="note">Note.</param>
    /// <param name="now">Time.</param>
    /// <exception cref="InvalidOperationException">When the item is not in the queue, was reviewed already, or the decision is unknown.</exception>
    public static void Record(string queue, string item, string reviewer, string decision, string? note, DateTimeOffset now)
    {
        if (decision is not ("pass" or "fail")) throw new InvalidOperationException("A decision is 'pass' or 'fail'.");
        if (string.IsNullOrWhiteSpace(reviewer)) throw new InvalidOperationException("A review needs the reviewer's identity.");
        var entries = JsonSerializer.Deserialize<List<ReviewEntry>>(File.ReadAllText(queue), HarnessJson.Options) ?? [];
        var index = entries.FindIndex(e => e.Item == item);
        if (index < 0) throw new InvalidOperationException($"Item {item} is not in the queue.");
        if (entries[index].Decision is not null) throw new InvalidOperationException($"Item {item} was already reviewed by {entries[index].Reviewer}.");
        entries[index] = entries[index] with { Reviewer = reviewer, Decision = decision, ReviewedAt = now, Note = note };
        File.WriteAllText(queue, JsonSerializer.Serialize(entries, HarnessJson.Options));
    }

    /// <summary>
    /// Turns a flagged production exchange into a candidate item (EV-F15): its text is redacted with the platform's
    /// detectors, and it is marked pending, so it runs only after a person reviews and approves it.
    /// </summary>
    /// <param name="id">New item id.</param>
    /// <param name="persona">Persona.</param>
    /// <param name="message">The person's message from the trace.</param>
    /// <param name="dataClasses">Data classes.</param>
    /// <param name="source">Where it came from (e.g. the trace id).</param>
    /// <returns>The candidate.</returns>
    public static EvaluationItem Promote(string id, string persona, string message, IReadOnlyList<string> dataClasses, string source) => new()
    {
        Id = id,
        Persona = persona,
        Message = LogRedactor.Default.Redact(message)!,
        DataClasses = dataClasses,
        Source = source,
        Review = "pending",
    };
}
