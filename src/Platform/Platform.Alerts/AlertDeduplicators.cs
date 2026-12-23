using System.Collections.Concurrent;
using StackExchange.Redis;

namespace Platform.Alerts;

/// <summary>
/// Claims the right to send one alert per key and window, across all replicas.
/// </summary>
public interface IAlertDeduplicator
{
    /// <summary>
    /// Returns <c>true</c> the first time a key is claimed within the window.
    /// </summary>
    /// <param name="key">Alert key (agent + kind).</param>
    /// <param name="window">Suppression window.</param>
    /// <returns>Whether the caller should send the alert.</returns>
    Task<bool> TryClaimAsync(string key, TimeSpan window);
}

/// <summary>
/// Redis implementation using <c>SET NX EX</c>.
/// </summary>
/// <param name="redis">Redis connection.</param>
public sealed class RedisAlertDeduplicator(IConnectionMultiplexer redis) : IAlertDeduplicator
{
    /// <inheritdoc />
    public Task<bool> TryClaimAsync(string key, TimeSpan window) =>
        redis.GetDatabase().StringSetAsync($"gw:alert:{key}", "1", window, When.NotExists);
}

/// <summary>
/// Single-process implementation for development and tests.
/// </summary>
/// <param name="clock">Time source.</param>
public sealed class InMemoryAlertDeduplicator(TimeProvider clock) : IAlertDeduplicator
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _claims = new();

    /// <inheritdoc />
    public Task<bool> TryClaimAsync(string key, TimeSpan window)
    {
        var now = clock.GetUtcNow();
        var claimed = false;
        _claims.AddOrUpdate(key, _ => { claimed = true; return now + window; }, (_, until) =>
        {
            if (now < until) return until;
            claimed = true;
            return now + window;
        });
        return Task.FromResult(claimed);
    }
}
