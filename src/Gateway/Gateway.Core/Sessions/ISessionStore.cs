namespace Gateway.Core.Sessions;

/// <summary>
/// Shared storage for gateway sessions. Implementations expire sessions after the configured idle and absolute
/// lifetimes.
/// </summary>
public interface ISessionStore
{
    /// <summary>
    /// Saves (creates or updates) a session.
    /// </summary>
    /// <param name="session">Session.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task completing when stored.</returns>
    Task SaveAsync(GatewaySession session, CancellationToken cancellationToken);

    /// <summary>
    /// Loads a session by id hash.
    /// </summary>
    /// <param name="idHash">Session id hash.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The session, or <c>null</c> when unknown or expired.</returns>
    Task<GatewaySession?> FindAsync(string idHash, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a session.
    /// </summary>
    /// <param name="idHash">Session id hash.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task completing when removed.</returns>
    Task DeleteAsync(string idHash, CancellationToken cancellationToken);
}
