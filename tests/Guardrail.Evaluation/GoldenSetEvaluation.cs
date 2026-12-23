using System.Text.Json;
using Platform.Guardrail.Detectors;

namespace Guardrail.Evaluation;

/// <summary>
/// Golden-set evaluation (GR-F06, GR-05, GR-O02, ADR-0015 decision 5). Each labelled sample is run through its pack.
/// Per finding kind, a true positive is an expected kind that was found, a false positive a kind found but not
/// expected, and a false negative a kind expected but not found. Recall and precision must meet the thresholds in
/// <c>evaluation-thresholds.json</c>. The run writes <c>evaluation-report.json</c> with the scores and the sample
/// indexes of every miss, never the text.
/// </summary>
public sealed class GoldenSetEvaluation
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Every kind meets its recall and precision thresholds.</summary>
    [Fact]
    public void EveryKind_MeetsThresholds()
    {
        var catalog = new DetectorCatalog();
        var samples = Load();
        var counts = new Dictionary<string, Counts>(StringComparer.Ordinal);
        var misses = new List<Miss>();

        foreach (var (sample, index) in samples.Select((s, i) => (s, i)))
        {
            var detector = catalog.Find(sample.Pack) ?? throw new InvalidOperationException($"Sample {index} names unknown pack '{sample.Pack}'.");
            var found = detector.Detect(sample.Text).Select(s => s.Kind).ToHashSet(StringComparer.Ordinal);
            var expected = sample.Kinds.ToHashSet(StringComparer.Ordinal);
            foreach (var kind in found.Union(expected))
            {
                var count = counts.TryGetValue(kind, out var existing) ? existing : new Counts(0, 0, 0);
                var hit = found.Contains(kind) && expected.Contains(kind);
                counts[kind] = hit ? count with { TruePositives = count.TruePositives + 1 }
                    : found.Contains(kind) ? count with { FalsePositives = count.FalsePositives + 1 }
                    : count with { FalseNegatives = count.FalseNegatives + 1 };
                if (!hit) misses.Add(new Miss(index, sample.Pack, kind, found.Contains(kind) ? "false-positive" : "false-negative"));
            }
        }

        var thresholds = Thresholds.Load();
        var scores = counts.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => c.Value.Score(c.Key, thresholds.For(c.Key))).ToList();
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "evaluation-report.json"), JsonSerializer.Serialize(new { scores, misses }, Json));

        var failing = scores.Where(s => !s.Passes).Select(s => $"{s.Kind}: recall {s.Recall:0.00} (min {s.MinRecall}), precision {s.Precision:0.00} (min {s.MinPrecision})").ToList();
        Assert.True(failing.Count == 0, string.Join(Environment.NewLine, failing));
        Assert.Contains(scores, s => s.Kind == "npi");
    }

    /// <summary>
    /// Loads the corpus.
    /// </summary>
    private static List<Sample> Load()
    {
        using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "detector-corpus.json"));
        return JsonDocument.Parse(stream).RootElement.GetProperty("samples").EnumerateArray()
            .Select(s => new Sample(s.GetProperty("pack").GetString()!, s.GetProperty("text").GetString()!, [.. s.GetProperty("kinds").EnumerateArray().Select(k => k.GetString()!)]))
            .ToList();
    }

    /// <summary>A labelled sample.</summary>
    /// <param name="Pack">Pack.</param>
    /// <param name="Text">Text.</param>
    /// <param name="Kinds">Expected kinds.</param>
    private sealed record Sample(string Pack, string Text, IReadOnlyList<string> Kinds);

    /// <summary>A miss, without the sample text.</summary>
    /// <param name="Sample">Sample index.</param>
    /// <param name="Pack">Pack.</param>
    /// <param name="Kind">Kind.</param>
    /// <param name="Type"><c>false-positive</c> or <c>false-negative</c>.</param>
    private sealed record Miss(int Sample, string Pack, string Kind, string Type);

    /// <summary>Counts for one kind.</summary>
    /// <param name="TruePositives">Found and expected.</param>
    /// <param name="FalsePositives">Found, not expected.</param>
    /// <param name="FalseNegatives">Expected, not found.</param>
    private sealed record Counts(int TruePositives, int FalsePositives, int FalseNegatives)
    {
        /// <summary>
        /// Scores the kind against its threshold.
        /// </summary>
        public Score Score(string kind, Threshold threshold)
        {
            var recall = TruePositives + FalseNegatives == 0 ? 1 : (double)TruePositives / (TruePositives + FalseNegatives);
            var precision = TruePositives + FalsePositives == 0 ? 1 : (double)TruePositives / (TruePositives + FalsePositives);
            return new Score(kind, TruePositives, FalsePositives, FalseNegatives, recall, precision, threshold.Recall, threshold.Precision);
        }
    }

    /// <summary>A kind's score.</summary>
    /// <param name="Kind">Kind.</param>
    /// <param name="TruePositives">True positives.</param>
    /// <param name="FalsePositives">False positives.</param>
    /// <param name="FalseNegatives">False negatives.</param>
    /// <param name="Recall">Recall.</param>
    /// <param name="Precision">Precision.</param>
    /// <param name="MinRecall">Recall threshold.</param>
    /// <param name="MinPrecision">Precision threshold.</param>
    private sealed record Score(string Kind, int TruePositives, int FalsePositives, int FalseNegatives, double Recall, double Precision, double MinRecall, double MinPrecision)
    {
        /// <summary>Whether both thresholds are met.</summary>
        public bool Passes => Recall >= MinRecall && Precision >= MinPrecision;
    }

    /// <summary>A threshold.</summary>
    /// <param name="Recall">Minimum recall.</param>
    /// <param name="Precision">Minimum precision.</param>
    private sealed record Threshold(double Recall, double Precision);

    /// <summary>The thresholds file.</summary>
    /// <param name="Default">Default threshold.</param>
    /// <param name="Kinds">Per-kind overrides.</param>
    private sealed record Thresholds(Threshold Default, Dictionary<string, Threshold> Kinds)
    {
        /// <summary>
        /// Returns a kind's threshold.
        /// </summary>
        public Threshold For(string kind) => Kinds.GetValueOrDefault(kind, Default);

        /// <summary>
        /// Loads the thresholds.
        /// </summary>
        public static Thresholds Load() =>
            JsonSerializer.Deserialize<Thresholds>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "evaluation-thresholds.json")), Json)
            ?? throw new InvalidDataException("evaluation-thresholds.json is empty.");
    }
}
