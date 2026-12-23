using System.Collections.Concurrent;

namespace Platform.Policy.Client.Caching;

/// <summary>
/// Single-process L2 policy cache for development and tests.
/// </summary>
/// <param name="clock">Time source.</param>
public sealed class InMemoryPolicyCacheStore(TimeProvider clock) : IPolicyCacheStore
{
    private readonly ConcurrentDictionary<string, (CachedPolicy Entry, DateTimeOffset ExpiresAt)> _entries = new();

    /// <inheritdoc />
    public event Action<Guid?>? Invalidated;

    /// <inheritdoc />
    public Task<CachedPolicy?> GetAsync(string principalId, CancellationToken cancellationToken) =>
        Task.FromResult(_entries.TryGetValue(principalId, out var stored) && clock.GetUtcNow() < stored.ExpiresAt ? stored.Entry : null);

    /// <inheritdoc />
    public Task SetAsync(string principalId, CachedPolicy entry, TimeSpan ttl, CancellationToken cancellationToken)
    {
        _entries[principalId] = (entry, clock.GetUtcNow() + ttl);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task InvalidateAgentAsync(Guid agentId, CancellationToken cancellationToken)
    {
        foreach (var key in _entries.Where(e => e.Value.Entry.Policy?.AgentId == agentId).Select(e => e.Key).ToList())
        {
            _entries.TryRemove(key, out _);
        }

        Invalidated?.Invoke(agentId);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task InvalidateAllAsync(CancellationToken cancellationToken)
    {
        _entries.Clear();
        Invalidated?.Invoke(null);
        return Task.CompletedTask;
    }
}
