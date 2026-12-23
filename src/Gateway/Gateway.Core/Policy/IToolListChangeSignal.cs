namespace Gateway.Core.Policy;

/// <summary>
/// Process-local signal that an agent's tool view may have changed (contract, lifecycle or catalog change), used to
/// push <c>notifications/tools/list_changed</c> on <c>subscriptions/listen</c> streams. Versioned so a change that
/// happens while a notification is being written is never lost.
/// </summary>
public interface IToolListChangeSignal
{
    /// <summary>
    /// Current change version for an agent (also advanced by changes affecting every agent).
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <returns>The version.</returns>
    long Version(Guid agentId);

    /// <summary>
    /// Completes when the agent's version moves past <paramref name="seen"/>.
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="seen">Last version the caller acted on.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The new version.</returns>
    Task<long> WaitForChangeAsync(Guid agentId, long seen, CancellationToken cancellationToken);

    /// <summary>
    /// Signals a change for one agent, or for every agent when <paramref name="agentId"/> is <c>null</c>.
    /// </summary>
    /// <param name="agentId">Agent, or <c>null</c>.</param>
    void Notify(Guid? agentId);
}
