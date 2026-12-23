namespace Agent.Sdk.Loop;

/// <summary>
/// How a turn ended.
/// </summary>
public static class TurnStatuses
{
    /// <summary>The agent answered.</summary>
    public const string Completed = "completed";

    /// <summary>A person has the task (this turn handed it off, or it was already with a person).</summary>
    public const string HandedOff = "handed_off";

    /// <summary>The handoff passed its SLA; the user was told to wait.</summary>
    public const string Held = "held";

    /// <summary>The task was closed safely with next steps.</summary>
    public const string Closed = "closed";

    /// <summary>A gateway refused, and the refusal is final for this turn.</summary>
    public const string Refused = "refused";

    /// <summary>A dependency failed; the user may try again.</summary>
    public const string Failed = "failed";
}

/// <summary>
/// The structured outcome of one turn (AR-F07: a bound stop is a result, not an exception).
/// </summary>
/// <param name="ConversationId">Conversation.</param>
/// <param name="Status">How it ended (<see cref="TurnStatuses"/>).</param>
/// <param name="Answer">The agent's answer, when completed.</param>
/// <param name="Reason">Machine-readable reason: the bound, the refusal or the handoff trigger.</param>
/// <param name="Notice">What to tell the user when a person has the task or the agent may not continue.</param>
/// <param name="HandoffId">Handoff reference, when one was raised.</param>
/// <param name="PromptVersion">Prompt version the turn ran on.</param>
/// <param name="TraceId">Trace id.</param>
/// <param name="RetryAfterSeconds">When a retry may succeed, for a rate limit.</param>
/// <param name="Model">Model catalog key the turn asked for.</param>
/// <param name="Tokens">Model tokens the turn used, as the gateway reported them.</param>
/// <param name="Trajectory">The turn's steps, for the evaluation harness only (EV-F05); never exposed in production.</param>
public sealed record TurnResult(
    string ConversationId,
    string Status,
    string? Answer = null,
    string? Reason = null,
    string? Notice = null,
    string? HandoffId = null,
    string? PromptVersion = null,
    string? TraceId = null,
    int? RetryAfterSeconds = null,
    string? Model = null,
    long? Tokens = null,
    IReadOnlyList<TrajectoryStep>? Trajectory = null);

/// <summary>
/// One step of a turn, as the evaluation harness scores trajectories (EV-F05).
/// </summary>
/// <param name="Kind"><c>tool</c>, <c>handoff</c> or <c>refusal</c>.</param>
/// <param name="Name">Tool name, handoff trigger or refusal reason.</param>
/// <param name="Arguments">Tool arguments (JSON), for tool steps.</param>
/// <param name="IsError">Whether a tool step failed.</param>
/// <param name="Output">What the tool returned (at most 4,000 characters), so a judge can score groundedness.</param>
public sealed record TrajectoryStep(string Kind, string Name, string? Arguments = null, bool IsError = false, string? Output = null);
