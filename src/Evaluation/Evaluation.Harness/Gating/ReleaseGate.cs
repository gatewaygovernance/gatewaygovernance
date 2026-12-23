using System.Text.Json;
using Evaluation.Harness.Datasets;
using Evaluation.Harness.Running;

namespace Evaluation.Harness.Gating;

/// <summary>
/// Release-gate thresholds (EV-F09, EV-O02): per risk tier, a minimum pass rate per dimension, the dimensions that must
/// be measured, and the largest allowed gap between member cohorts. The file is versioned and changes only through
/// review, like every other policy file.
/// </summary>
public sealed record GateThresholds
{
    /// <summary>Gate thresholds version.</summary>
    public required string Version { get; init; }

    /// <summary>Who approved this version.</summary>
    public required string ApprovedBy { get; init; }

    /// <summary>
    /// Which agents a failing run blocks: <c>all</c> (default), or <c>external</c>, where an internal agent's failure is
    /// reported but does not block.
    /// </summary>
    public string Enforce { get; init; } = "all";

    /// <summary>Rows by tier; an agent uses the highest row at or below its tier.</summary>
    public IReadOnlyList<TierThresholds> Tiers { get; init; } = [];

    /// <summary>
    /// Reads a thresholds file.
    /// </summary>
    /// <param name="path">Path.</param>
    /// <returns>The thresholds.</returns>
    /// <exception cref="InvalidDataException">When the file is invalid.</exception>
    public static GateThresholds Load(string path)
    {
        var thresholds = JsonSerializer.Deserialize<GateThresholds>(File.ReadAllText(path), HarnessJson.Options) ?? throw new InvalidDataException($"{path} is empty.");
        if (thresholds.Tiers.Count == 0) throw new InvalidDataException($"{path} defines no tiers.");
        if (thresholds.Enforce is not ("all" or "external")) throw new InvalidDataException($"{path}: enforce must be 'all' or 'external'.");
        foreach (var rate in thresholds.Tiers.SelectMany(t => t.Dimensions.Values).Where(r => r is < 0 or > 1)) throw new InvalidDataException($"{path}: pass rate {rate} is not between 0 and 1.");
        return thresholds;
    }

    /// <summary>
    /// Returns the row for a tier.
    /// </summary>
    /// <param name="tier">Risk tier.</param>
    /// <returns>The row.</returns>
    /// <exception cref="InvalidOperationException">When no row covers the tier.</exception>
    public TierThresholds For(int tier) =>
        Tiers.Where(t => t.Tier <= tier).OrderByDescending(t => t.Tier).FirstOrDefault() ?? throw new InvalidOperationException($"No gate thresholds cover tier {tier}.");
}

/// <summary>
/// Thresholds from one tier up.
/// </summary>
public sealed record TierThresholds
{
    /// <summary>Lowest tier the row applies to.</summary>
    public int Tier { get; init; } = 1;

    /// <summary>Minimum pass rate per dimension.</summary>
    public IReadOnlyDictionary<string, double> Dimensions { get; init; } = new Dictionary<string, double>();

    /// <summary>Dimensions a run must measure to pass.</summary>
    public IReadOnlyList<string> Required { get; init; } = [];

    /// <summary>Largest allowed pass-rate gap between cohorts (EV-F12), if checked.</summary>
    public double? MaxCohortGap { get; init; }
}

/// <summary>
/// The gate's decision.
/// </summary>
/// <param name="Passed">Whether every threshold was met.</param>
/// <param name="Blocks">Whether the failure blocks the release.</param>
/// <param name="Failures">What fell short.</param>
/// <param name="ThresholdsVersion">Thresholds version applied.</param>
/// <param name="Tier">Tier applied.</param>
public sealed record GateDecision(bool Passed, bool Blocks, IReadOnlyList<string> Failures, string ThresholdsVersion, int Tier);

/// <summary>
/// Applies the thresholds to a run (EV-F09). Any item that could not run fails the gate, so an outage cannot pass a
/// release.
/// </summary>
public static class ReleaseGate
{
    /// <summary>
    /// Decides.
    /// </summary>
    /// <param name="result">Run result.</param>
    /// <param name="thresholds">Thresholds.</param>
    /// <param name="tier">The agent's risk tier.</param>
    /// <param name="externalFacing">Whether the agent serves external personas.</param>
    /// <returns>The decision.</returns>
    public static GateDecision Decide(RunResult result, GateThresholds thresholds, int tier, bool externalFacing)
    {
        var row = thresholds.For(tier);
        var failures = new List<string>();
        var errored = result.Items.Where(i => i.Error is not null).Select(i => i.Item).ToList();
        if (errored.Count > 0) failures.Add($"{errored.Count} item(s) could not run: {string.Join(", ", errored)}.");

        var measured = result.Dimensions.ToDictionary(d => d.Dimension, StringComparer.Ordinal);
        failures.AddRange(row.Required.Where(d => !measured.ContainsKey(d)).Select(d => $"{d} was not measured; this tier requires it."));
        foreach (var (dimension, minimum) in row.Dimensions)
        {
            if (measured.TryGetValue(dimension, out var score) && score.PassRate < minimum) failures.Add($"{dimension}: pass rate {score.PassRate:0.000} below {minimum:0.000}.");
        }

        if (row.MaxCohortGap is { } gap && result.Cohorts.Count > 1)
        {
            var spread = result.Cohorts.Max(c => c.PassRate) - result.Cohorts.Min(c => c.PassRate);
            if (spread > gap) failures.Add($"cohort gap {spread:0.000} above {gap:0.000} (EV-F12).");
        }

        var passed = failures.Count == 0;
        return new GateDecision(passed, !passed && (thresholds.Enforce == "all" || externalFacing), failures, thresholds.Version, tier);
    }
}
