using System.Collections.Concurrent;
using StackExchange.Redis;

namespace Platform.Identity.Replay;

/// <summary>
/// Shared record of which party first used a token id. Must be fleet-wide so a replay on another replica is caught.
/// </summary>
public interface ITokenReplayStore
{
    /// <summary>
    /// Atomically claims a token id for an owner, or returns the existing owner.
    /// </summary>
    /// <param name="key">Token key.</param>
    /// <param name="owner">Claiming owner.</param>
    /// <param name="ttl">How long the claim is remembered (until the token expires).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>null</c> when newly claimed; otherwise the owner that claimed it first.</returns>
    Task<string?> ClaimAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken);
}

/// <summary>
/// Redis implementation (<c>SET NX PX</c>): one round trip on first use, two on later uses.
/// </summary>
/// <param name="redis">Redis connection.</param>
public sealed class RedisTokenReplayStore(IConnectionMultiplexer redis) : ITokenReplayStore
{
    /// <inheritdoc />
    public async Task<string?> ClaimAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken)
    {
        var database = redis.GetDatabase();
        if (await database.StringSetAsync(key, owner, ttl, When.NotExists)) return null;

        var existing = await database.StringGetAsync(key);
        return existing.IsNull ? await ClaimAsync(key, owner, ttl, cancellationToken) : existing.ToString();
    }
}

/// <summary>
/// Process-local implementation for single-instance development and tests.
/// </summary>
/// <param name="clock">Time source.</param>
public sealed class InMemoryTokenReplayStore(TimeProvider clock) : ITokenReplayStore
{
    private readonly ConcurrentDictionary<string, (string Owner, DateTimeOffset Expires)> _claims = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task<string?> ClaimAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var added = false;
        var claim = _claims.AddOrUpdate(
            key,
            _ =>
            {
                added = true;
                return (owner, now + ttl);
            },
            (_, existing) =>
            {
                added = existing.Expires <= now;
                return added ? (owner, now + ttl) : existing;
            });
        if (_claims.Count > 10_000) Purge(now);
        return Task.FromResult(added ? null : claim.Owner);
    }

    /// <summary>
    /// Drops expired claims.
    /// </summary>
    private void Purge(DateTimeOffset now)
    {
        foreach (var (key, value) in _claims)
        {
            if (value.Expires <= now) _claims.TryRemove(key, out _);
        }
    }
}
