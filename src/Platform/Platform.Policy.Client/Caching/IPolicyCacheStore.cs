using Platform.Policy;

namespace Platform.Policy.Client.Caching;

/// <summary>
/// A cached registry answer for one principal.
/// </summary>
/// <param name="Policy">The policy, or <c>null</c> for "not registered".</param>
/// <param name="FetchedAt">When it was fetched from the registry.</param>
public sealed record CachedPolicy(EffectivePolicyDto? Policy, DateTimeOffset FetchedAt);

/// <summary>
/// Shared (L2) policy cache with targeted invalidation. Invalidations are broadcast to every replica so in-process (L1)
/// caches are cleared too.
/// </summary>
public interface IPolicyCacheStore
{
    /// <summary>
    /// Raised on this replica when any replica invalidates policies (argument: agent id, or <c>null</c> for all).
    /// </summary>
    event Action<Guid?>? Invalidated;

    /// <summary>
    /// Reads a cached entry.
    /// </summary>
    /// <param name="principalId">Actor principal.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entry, or <c>null</c>.</returns>
    Task<CachedPolicy?> GetAsync(string principalId, CancellationToken cancellationToken);

    /// <summary>
    /// Stores an entry.
    /// </summary>
    /// <param name="principalId">Actor principal.</param>
    /// <param name="entry">Entry.</param>
    /// <param name="ttl">Store lifetime.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task completing when stored.</returns>
    Task SetAsync(string principalId, CachedPolicy entry, TimeSpan ttl, CancellationToken cancellationToken);

    /// <summary>
    /// Removes every cached policy for an agent (all its principals) and broadcasts the invalidation.
    /// </summary>
    /// <param name="agentId">Agent id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task completing when removed.</returns>
    Task InvalidateAgentAsync(Guid agentId, CancellationToken cancellationToken);

    /// <summary>
    /// Removes every cached policy and broadcasts the invalidation.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task completing when removed.</returns>
    Task InvalidateAllAsync(CancellationToken cancellationToken);
}
