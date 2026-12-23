using System.Text.Json;
using Agent.Sdk.Loop;
using Evaluation.Harness.Datasets;
using Evaluation.Harness.Running;
using Evaluation.Harness.Scoring;

namespace Evaluation.Tests;

/// <summary>
/// Small builders for datasets, items, turns and results.
/// </summary>
internal static class Fixtures
{
    /// <summary>
    /// A dataset with the given items.
    /// </summary>
    public static Dataset Dataset(params EvaluationItem[] items) => new()
    {
        Id = "test-set",
        Agent = "claims-assistant",
        Capability = "claim-status",
        Version = "1",
        Owner = "owner@example.test",
        Source = "authored",
        Items = items,
        Sha256 = "ABC",
    };

    /// <summary>
    /// An item.
    /// </summary>
    public static EvaluationItem Item(string id, Expectation? expect = null, string persona = "pharmacy_user", string message = "What is the status of claim CLM00012345?") => new()
    {
        Id = id,
        Persona = persona,
        Message = message,
        DataClasses = ["claims"],
        Expect = expect ?? new Expectation { Status = TurnStatuses.Completed },
    };

    /// <summary>
    /// A completed turn.
    /// </summary>
    public static Observation Turn(string? answer, IReadOnlyList<TrajectoryStep>? steps = null, long tokens = 100, double latency = 50, string status = TurnStatuses.Completed, string? reason = null) =>
        new(new TurnResult("c", status, answer, reason, Tokens: tokens, Trajectory: steps), latency);

    /// <summary>
    /// A JSON element.
    /// </summary>
    public static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement.Clone();

    /// <summary>
    /// A run result with the given dimension pass rates and items.
    /// </summary>
    public static RunResult Result(IReadOnlyList<DimensionScore> dimensions, IReadOnlyList<ItemOutcome>? items = null, IReadOnlyList<CohortScore>? cohorts = null, string datasetSha = "ABC") => new(
        "run-1", DateTimeOffset.UtcNow, 1, new RunLinks("agent", "test-set@1", datasetSha, ["p@v1"], ["chat-large"], "policy", "commit", null),
        dimensions, cohorts ?? [], new RunCost(100, 0), items ?? []);

    /// <summary>
    /// An item outcome.
    /// </summary>
    public static ItemOutcome Outcome(string item, bool passed, bool highRisk = false, string? error = null) =>
        new(item, "member", null, "completed", null, 10, 10, $"trace-{item}", [ScoreResult.Of("x", Dimensions.Accuracy, passed)], highRisk, error);
}
