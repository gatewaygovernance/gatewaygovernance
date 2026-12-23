using System.Text.Json.Nodes;

namespace Gateway.Core.Pipeline;

/// <summary>
/// Relays a long-running call's progress to the agent while the call runs (MS-N07): set by the transport when the agent
/// asked for progress (<c>_meta.progressToken</c>) and accepts a streamed response.
/// </summary>
public interface IProgressRelay
{
    /// <summary>Whether a notification has been sent, so the final response must follow on the same stream.</summary>
    bool Started { get; }

    /// <summary>Whether the relay's limit is reached, so further notifications are dropped (and need no inspection).</summary>
    bool Exhausted { get; }

    /// <summary>
    /// Sends one <c>notifications/progress</c> to the agent under its own progress token. Notifications past the relay's
    /// limit are dropped.
    /// </summary>
    /// <param name="progress">Progress value from the server.</param>
    /// <param name="total">Total, if the server gave one.</param>
    /// <param name="message">Inspected message, if any.</param>
    /// <returns>A task completing when written.</returns>
    Task SendAsync(JsonNode progress, JsonNode? total, string? message);
}
