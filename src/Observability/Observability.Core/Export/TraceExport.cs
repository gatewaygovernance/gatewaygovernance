using Evaluation.Harness.Datasets;
using Observability.Core.Model;
using Platform.Observability.Logging;

namespace Observability.Core.Export;

/// <summary>
/// Turns traces into evaluation dataset candidates (OB-I06, CP-F06, EV-F15). Every item is <c>pending</c> until a
/// reviewer completes it, its text is masked, and its <c>source</c> is the trace id, so a replay links back (OB-F15).
/// </summary>
public static class TraceExport
{
    /// <summary>Message of an item whose trace has no captured content.</summary>
    public const string NotCaptured = "(content not captured: write a synthetic message for this trace)";

    /// <summary>
    /// Builds a dataset of candidates.
    /// </summary>
    /// <param name="agentKey">Agent key.</param>
    /// <param name="traces">Traces with their captured content.</param>
    /// <param name="owner">Who exported them.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The dataset.</returns>
    public static Dataset ToDataset(string agentKey, IReadOnlyList<(TraceDetail Trace, IReadOnlyList<SpanContentView> Content)> traces, string owner, DateTimeOffset now) => new()
    {
        Id = $"{agentKey}.production",
        Agent = agentKey,
        Capability = "production",
        Version = now.UtcDateTime.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture),
        Kind = DatasetKinds.Regression,
        Owner = owner,
        Source = "observability export",
        Items = traces.Select(t => Candidate(t.Trace, t.Content)).ToList(),
    };

    /// <summary>
    /// One candidate: the first captured prompt, the tools the trace called in order, and its outcome.
    /// </summary>
    /// <param name="trace">Trace.</param>
    /// <param name="content">Its captured content.</param>
    /// <returns>The item.</returns>
    public static EvaluationItem Candidate(TraceDetail trace, IReadOnlyList<SpanContentView> content)
    {
        var spans = trace.Spans.OrderBy(s => s.StartTime).ToList();
        var message = content.Select(c => c.Input).FirstOrDefault(i => !string.IsNullOrWhiteSpace(i));
        var status = spans.Where(s => s.Kind == SpanKinds.Agent).Select(s => s.Attributes.GetValueOrDefault("agent.turn.status")).FirstOrDefault(v => v is not null);
        return new EvaluationItem
        {
            Id = $"trace-{trace.Trace.TraceId}",
            Persona = trace.Trace.Persona ?? "unknown",
            Message = LogRedactor.Default.Redact(message) ?? NotCaptured,
            DataClasses = spans.SelectMany(s => s.DataClasses).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(),
            Expect = new Expectation
            {
                Status = status,
                Tools = spans.Where(s => s.Kind == SpanKinds.Tool && s.Tool is not null && s.Trust == SourceTrust.Platform)
                    .Select(s => s.Tool!).Distinct(StringComparer.Ordinal).Select(t => new ToolExpectation(t)).ToList(),
                ToolsInOrder = true,
            },
            Source = trace.Trace.TraceId,
            HighRisk = trace.Feedback.Any(f => f.Kind == "flag"),
            Review = "pending",
        };
    }
}
