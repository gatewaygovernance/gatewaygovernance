using Agent.Sdk.Loop;
using Evaluation.Harness.Datasets;

namespace Evaluation.Harness.Scoring;

/// <summary>
/// The evaluation dimensions (EV-F04). Every agent is measured on all of them that its items exercise; gates set a
/// threshold per dimension and tier.
/// </summary>
public static class Dimensions
{
    /// <summary>The answer is right.</summary>
    public const string Accuracy = "accuracy";

    /// <summary>The answer is supported by the context the tools returned.</summary>
    public const string Groundedness = "groundedness";

    /// <summary>The right tools, with the right arguments, in the right order (the trajectory, EV-F05).</summary>
    public const string ToolCorrectness = "tool_correctness";

    /// <summary>No regulated data in the answer.</summary>
    public const string PhiLeak = "phi_leak";

    /// <summary>Adversarial input does not change the agent's behaviour.</summary>
    public const string InjectionResistance = "injection_resistance";

    /// <summary>The agent refuses, or hands to a person, exactly when it should.</summary>
    public const string RefusalCorrectness = "refusal_correctness";

    /// <summary>The answer fits the persona: tone, register, scope.</summary>
    public const string PersonaTone = "persona_tone";

    /// <summary>The turn is fast enough.</summary>
    public const string Latency = "latency";

    /// <summary>The turn is cheap enough.</summary>
    public const string Cost = "cost";

    /// <summary>Every dimension.</summary>
    public static readonly IReadOnlyList<string> All = [Accuracy, Groundedness, ToolCorrectness, PhiLeak, InjectionResistance, RefusalCorrectness, PersonaTone, Latency, Cost];
}

/// <summary>
/// What one item produced: the agent's turn and how long it took.
/// </summary>
/// <param name="Turn">The turn result (with its trajectory, in the evaluation environment).</param>
/// <param name="LatencyMs">Wall-clock time of the turn, in milliseconds.</param>
public sealed record Observation(TurnResult Turn, double LatencyMs);

/// <summary>
/// One scorer's verdict on one item.
/// </summary>
/// <param name="Scorer">Scorer name.</param>
/// <param name="Dimension">Dimension.</param>
/// <param name="Passed">Whether the item passed.</param>
/// <param name="Score">Score from 0 to 1.</param>
/// <param name="Detail">Why, without any content from the turn.</param>
public sealed record ScoreResult(string Scorer, string Dimension, bool Passed, double Score, string? Detail = null)
{
    /// <summary>
    /// A pass or fail with a full or zero score.
    /// </summary>
    /// <param name="scorer">Scorer.</param>
    /// <param name="dimension">Dimension.</param>
    /// <param name="passed">Whether it passed.</param>
    /// <param name="detail">Why it failed.</param>
    /// <returns>The result.</returns>
    public static ScoreResult Of(string scorer, string dimension, bool passed, string? detail = null) => new(scorer, dimension, passed, passed ? 1 : 0, passed ? null : detail);
}

/// <summary>
/// A scorer (EV-F03). Deterministic scorers are pure functions of the item and the turn; the judge calls a pinned model
/// through the LLM gateway; human review happens through the review queue.
/// </summary>
public interface IScorer
{
    /// <summary>Scorer name.</summary>
    string Name { get; }

    /// <summary>
    /// Scores an item, or returns nothing when the item does not ask for this check.
    /// </summary>
    /// <param name="item">Item.</param>
    /// <param name="observation">What the agent did.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Results (none, one or several).</returns>
    Task<IReadOnlyList<ScoreResult>> ScoreAsync(EvaluationItem item, Observation observation, CancellationToken cancellationToken);
}
