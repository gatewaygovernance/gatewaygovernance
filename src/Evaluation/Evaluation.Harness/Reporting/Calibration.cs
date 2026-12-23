using Agent.Sdk.Loop;
using Evaluation.Harness.Datasets;
using Evaluation.Harness.Scoring;

namespace Evaluation.Harness.Reporting;

/// <summary>
/// How well the judge agrees with human labels (EV-F03), and how stable it is when it scores the same item twice
/// (EV-N02).
/// </summary>
/// <param name="Judge">Judge model and version.</param>
/// <param name="Rubric">Rubric and version.</param>
/// <param name="Items">Items scored.</param>
/// <param name="Agreement">Share of items where the judge's pass or fail matched the human label.</param>
/// <param name="MaxSpread">Largest difference between repeated scores.</param>
/// <param name="WithinTolerance">Whether every item's repeats agreed within the judge's tolerance.</param>
public sealed record CalibrationReport(string Judge, string Rubric, int Items, double Agreement, double MaxSpread, bool WithinTolerance);

/// <summary>
/// Calibrates a judge against a human-labelled calibration set: each item carries a recorded answer and the human's
/// pass or fail, the judge scores it with the rubric, and the report gives the agreement and the repeat spread.
/// </summary>
public static class Calibration
{
    /// <summary>
    /// Calibrates.
    /// </summary>
    /// <param name="judge">Judge.</param>
    /// <param name="rubric">Rubric.</param>
    /// <param name="dataset">A calibration dataset (items carry <c>expect.answer</c> as the recorded answer and <c>humanLabel</c>).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The report.</returns>
    /// <exception cref="InvalidOperationException">When the dataset is not a calibration set.</exception>
    public static async Task<CalibrationReport> RunAsync(JudgeScorer judge, Rubric rubric, Dataset dataset, CancellationToken cancellationToken = default)
    {
        if (dataset.Kind != DatasetKinds.Calibration) throw new InvalidOperationException($"{dataset.Reference} is not a calibration set.");
        var agreed = 0;
        var maxSpread = 0.0;
        foreach (var item in dataset.Items)
        {
            var observation = new Observation(new TurnResult($"calibration-{item.Id}", TurnStatuses.Completed, item.Expect.Answer), 0);
            var scores = new List<double>();
            for (var i = 0; i < Math.Max(1, judge.Options.Repeats); i++) scores.Add(await judge.JudgeAsync(rubric, item, observation, cancellationToken));
            maxSpread = Math.Max(maxSpread, scores.Max() - scores.Min());
            if (scores.Average() >= rubric.PassScore == item.HumanLabel) agreed++;
        }

        return new CalibrationReport(
            $"{judge.Options.Model}@{judge.Options.ModelVersion}", $"{rubric.Id}@{rubric.Version}", dataset.Items.Count,
            dataset.Items.Count == 0 ? 0 : agreed / (double)dataset.Items.Count, maxSpread, maxSpread <= judge.Options.Tolerance);
    }
}
