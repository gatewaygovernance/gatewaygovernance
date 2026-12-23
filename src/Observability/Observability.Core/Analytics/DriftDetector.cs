using Observability.Core.Model;
using Observability.Core.Packs;
using Platform.Alerts;

namespace Observability.Core.Analytics;

/// <summary>
/// One drift signal past its threshold.
/// </summary>
/// <param name="Signal">Signal (<see cref="DriftSignals"/>).</param>
/// <param name="Severity">Alert severity.</param>
/// <param name="Baseline">Baseline value.</param>
/// <param name="Current">Current value.</param>
/// <param name="Threshold">Threshold crossed.</param>
/// <param name="Detail">Content-free description.</param>
public sealed record DriftFinding(string Signal, string Severity, double Baseline, double Current, double Threshold, string Detail);

/// <summary>
/// Drift signal names (OB-F07).
/// </summary>
public static class DriftSignals
{
    /// <summary>Online evaluation pass rate fell.</summary>
    public const string EvaluationScore = "evaluation_score";

    /// <summary>Guardrail block rate rose.</summary>
    public const string GuardrailBlockRate = "guardrail_block_rate";

    /// <summary>Tool usage pattern changed.</summary>
    public const string ToolUsage = "tool_usage";

    /// <summary>Output length changed.</summary>
    public const string OutputLength = "output_length";

    /// <summary>Finish and refusal reasons changed.</summary>
    public const string RefusalDistribution = "refusal_distribution";

    /// <summary>A model or model version not seen in the baseline answered.</summary>
    public const string ModelChange = "model_change";
}

/// <summary>
/// Compares a current window with a baseline window per agent (OB-F07, CP-F05).
/// </summary>
public static class DriftDetector
{
    /// <summary>
    /// Finds the signals past their thresholds.
    /// </summary>
    /// <param name="baseline">Baseline window.</param>
    /// <param name="current">Current window.</param>
    /// <param name="thresholds">The agent's thresholds.</param>
    /// <returns>Findings; empty when nothing drifted.</returns>
    public static IReadOnlyList<DriftFinding> Compare(WindowProfile baseline, WindowProfile current, DriftThresholds thresholds)
    {
        var findings = new List<DriftFinding>();
        var min = thresholds.MinimumSamples;

        if (baseline.Evaluations >= min && current.Evaluations >= min && baseline.EvaluationPassRate is { } before && current.EvaluationPassRate is { } now
            && before - now > thresholds.EvaluationDrop)
        {
            findings.Add(new(DriftSignals.EvaluationScore, AlertSeverity.Warn, before, now, thresholds.EvaluationDrop, $"Online evaluation pass rate fell from {before:P0} to {now:P0}."));
        }

        if (baseline.Inspected >= min && current.Inspected >= min)
        {
            var was = AgentSignals.Rate(baseline.GuardrailBlocks, baseline.Inspected);
            var @is = AgentSignals.Rate(current.GuardrailBlocks, current.Inspected);
            if (@is - was > thresholds.GuardrailBlockRise)
                findings.Add(new(DriftSignals.GuardrailBlockRate, AlertSeverity.Warn, was, @is, thresholds.GuardrailBlockRise, $"Guardrail block rate rose from {was:P1} to {@is:P1}."));
        }

        if (baseline.Tools.Values.Sum() >= min && current.Tools.Values.Sum() >= min)
        {
            var divergence = JensenShannon(baseline.Tools, current.Tools);
            if (divergence > thresholds.ToolDivergence)
                findings.Add(new(DriftSignals.ToolUsage, AlertSeverity.Warn, 0, divergence, thresholds.ToolDivergence, $"Tool usage diverged from the baseline (JSD {divergence:0.00})."));
        }

        var baselineCalls = baseline.Finishes.Values.Sum();
        var currentCalls = current.Finishes.Values.Sum();
        if (baselineCalls >= min && currentCalls >= min)
        {
            if (baseline.MeanOutputTokens is { } was && was > 0 && current.MeanOutputTokens is { } @is && Math.Abs(@is - was) / was > thresholds.OutputLengthChange)
                findings.Add(new(DriftSignals.OutputLength, AlertSeverity.Warn, was, @is, thresholds.OutputLengthChange, $"Mean output length moved from {was:0} to {@is:0} tokens."));

            var divergence = JensenShannon(baseline.Finishes, current.Finishes);
            if (divergence > thresholds.FinishDivergence)
                findings.Add(new(DriftSignals.RefusalDistribution, AlertSeverity.Warn, 0, divergence, thresholds.FinishDivergence, $"Finish and refusal reasons diverged from the baseline (JSD {divergence:0.00})."));
        }

        var unseen = current.Models.Except(baseline.Models, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (thresholds.AlertOnModelChange && baseline.Models.Count > 0 && unseen.Count > 0)
            findings.Add(new(DriftSignals.ModelChange, AlertSeverity.Critical, baseline.Models.Count, unseen.Count, 0, $"Model not seen in the baseline answered: {string.Join(", ", unseen)}."));

        return findings;
    }

    /// <summary>
    /// Jensen-Shannon divergence of two count distributions, base 2, so it lies between 0 and 1.
    /// </summary>
    /// <param name="left">Counts.</param>
    /// <param name="right">Counts.</param>
    /// <returns>Divergence.</returns>
    public static double JensenShannon(IReadOnlyDictionary<string, long> left, IReadOnlyDictionary<string, long> right)
    {
        double leftTotal = left.Values.Sum(), rightTotal = right.Values.Sum();
        if (leftTotal == 0 || rightTotal == 0) return 0;
        var divergence = 0d;
        foreach (var key in left.Keys.Union(right.Keys))
        {
            var p = left.GetValueOrDefault(key) / leftTotal;
            var q = right.GetValueOrDefault(key) / rightTotal;
            var m = (p + q) / 2;
            if (p > 0) divergence += 0.5 * p * Math.Log2(p / m);
            if (q > 0) divergence += 0.5 * q * Math.Log2(q / m);
        }

        return Math.Clamp(divergence, 0, 1);
    }
}
