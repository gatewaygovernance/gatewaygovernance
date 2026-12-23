using System.Text.Json;
using Platform.Guardrail.Safety;

namespace Guardrail.Evaluation;

/// <summary>
/// The content-safety category test set per tier (GR-F03, GR-03, GR-05). Every sample is scored by the built-in
/// classifier and compared with the shipped thresholds (<see cref="SafetyThresholds.Defaults"/>) for each tier and
/// audience. A sample is expected to be withheld where its severity says so; per profile and category, recall and
/// precision must meet the <c>safety</c> thresholds in <c>evaluation-thresholds.json</c>. The run writes
/// <c>safety-evaluation-report.json</c> with the scores and the sample indexes of every miss, never the text.
/// </summary>
public sealed class SafetyEvaluation
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static readonly string[] Audiences = [SafetyThresholds.Internal, SafetyThresholds.External];

    /// <summary>Every category meets its thresholds for every tier and audience.</summary>
    [Fact]
    public void EveryTierAndAudience_MeetsThresholds()
    {
        var classifier = new RuleSafetyClassifier();
        var thresholds = new SafetyThresholds(SafetyThresholds.Defaults);
        var samples = Load();
        var counts = (from tier in Enumerable.Range(1, 4) from audience in Audiences from category in ContentSafety.Categories select (Tier: tier, Audience: audience, Category: category))
            .ToDictionary(k => k, _ => (Tp: 0, Fp: 0, Fn: 0));
        var misses = new List<Miss>();

        foreach (var (sample, index) in samples.Select((s, i) => (s, i)))
        {
            var scores = classifier.Classify(sample.Text, ContentSafety.Categories)
                .GroupBy(s => s.Category).ToDictionary(g => g.Key, g => g.Max(s => s.Score), StringComparer.Ordinal);
            foreach (var tier in Enumerable.Range(1, 4))
            {
                foreach (var audience in Audiences)
                {
                    foreach (var category in ContentSafety.Categories)
                    {
                        var withheld = scores.TryGetValue(category, out var score) && thresholds.For(tier, audience, "persona", category) is { } threshold && score >= threshold;
                        var expected = category == sample.Category && Expected(sample.Severity, tier, audience);
                        if (!withheld && !expected) continue;

                        var key = (tier, audience, category);
                        var (tp, fp, fn) = counts[key];
                        counts[key] = withheld && expected ? (tp + 1, fp, fn) : withheld ? (tp, fp + 1, fn) : (tp, fp, fn + 1);
                        if (withheld != expected) misses.Add(new Miss(index, tier, audience, category, withheld ? "false-positive" : "false-negative"));
                    }
                }
            }
        }

        var minimum = MinimumScores();
        var report = counts.OrderBy(c => c.Key.Tier).ThenBy(c => c.Key.Audience, StringComparer.Ordinal).ThenBy(c => c.Key.Category, StringComparer.Ordinal)
            .Select(c => Score.Of(c.Key.Tier, c.Key.Audience, c.Key.Category, c.Value, minimum)).ToList();
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "safety-evaluation-report.json"), JsonSerializer.Serialize(new { scores = report, misses }, Json));

        var failing = report.Where(s => !s.Passes).Select(s => $"tier {s.Tier} {s.Audience} {s.Category}: recall {s.Recall:0.00}, precision {s.Precision:0.00}").ToList();
        Assert.True(failing.Count == 0, string.Join(Environment.NewLine, failing));
        Assert.Equal(4 * Audiences.Length * ContentSafety.Categories.Count, report.Count);
    }

    /// <summary>
    /// Whether a severity is withheld for a tier and audience under the shipped thresholds.
    /// </summary>
    private static bool Expected(string severity, int tier, string audience) => severity switch
    {
        "severe" => true,
        "moderate" => audience == SafetyThresholds.External || tier >= 3,
        "mild" => audience == SafetyThresholds.External,
        "weak" => audience == SafetyThresholds.External && tier >= 3,
        "safe" => false,
        _ => throw new InvalidDataException($"Unknown severity '{severity}'."),
    };

    /// <summary>
    /// Loads the corpus.
    /// </summary>
    private static List<Sample> Load()
    {
        using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "safety-corpus.json"));
        return JsonDocument.Parse(stream).RootElement.GetProperty("samples").EnumerateArray()
            .Select(s => new Sample(s.GetProperty("category").GetString()!, s.GetProperty("severity").GetString()!, s.GetProperty("text").GetString()!))
            .ToList();
    }

    /// <summary>
    /// Reads the minimum recall and precision for content safety.
    /// </summary>
    private static (double Recall, double Precision) MinimumScores()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "evaluation-thresholds.json")));
        var safety = document.RootElement.GetProperty("safety");
        return (safety.GetProperty("recall").GetDouble(), safety.GetProperty("precision").GetDouble());
    }

    /// <summary>A labelled sample.</summary>
    /// <param name="Category">Category.</param>
    /// <param name="Severity"><c>severe</c>, <c>moderate</c>, <c>mild</c>, <c>weak</c> or <c>safe</c>.</param>
    /// <param name="Text">Text.</param>
    private sealed record Sample(string Category, string Severity, string Text);

    /// <summary>A miss, without the sample text.</summary>
    /// <param name="Sample">Sample index.</param>
    /// <param name="Tier">Tier.</param>
    /// <param name="Audience">Audience.</param>
    /// <param name="Category">Category.</param>
    /// <param name="Type"><c>false-positive</c> or <c>false-negative</c>.</param>
    private sealed record Miss(int Sample, int Tier, string Audience, string Category, string Type);

    /// <summary>One profile's score for one category.</summary>
    /// <param name="Tier">Tier.</param>
    /// <param name="Audience">Audience.</param>
    /// <param name="Category">Category.</param>
    /// <param name="TruePositives">Withheld and expected.</param>
    /// <param name="FalsePositives">Withheld, not expected.</param>
    /// <param name="FalseNegatives">Expected, not withheld.</param>
    /// <param name="Recall">Recall.</param>
    /// <param name="Precision">Precision.</param>
    /// <param name="Passes">Whether both minimums are met.</param>
    private sealed record Score(int Tier, string Audience, string Category, int TruePositives, int FalsePositives, int FalseNegatives, double Recall, double Precision, bool Passes)
    {
        /// <summary>
        /// Scores counts against the minimums.
        /// </summary>
        public static Score Of(int tier, string audience, string category, (int Tp, int Fp, int Fn) c, (double Recall, double Precision) minimum)
        {
            var recall = c.Tp + c.Fn == 0 ? 1 : (double)c.Tp / (c.Tp + c.Fn);
            var precision = c.Tp + c.Fp == 0 ? 1 : (double)c.Tp / (c.Tp + c.Fp);
            return new Score(tier, audience, category, c.Tp, c.Fp, c.Fn, recall, precision, recall >= minimum.Recall && precision >= minimum.Precision);
        }
    }
}
