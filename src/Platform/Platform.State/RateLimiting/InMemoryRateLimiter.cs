using System.Collections.Concurrent;

namespace Platform.State.RateLimiting;

/// <summary>
/// Single-process sliding-window limiter for development and tests (same arithmetic as <see cref="RedisRateLimiter"/>).
/// </summary>
/// <param name="clock">Time source.</param>
public sealed class InMemoryRateLimiter(TimeProvider clock) : IRateLimiter
{
    private readonly ConcurrentDictionary<(string Key, long Index), long> _counts = new();
    private readonly ConcurrentDictionary<string, (long Count, DateTimeOffset ResetAt)> _breaches = new();
    private readonly object _gate = new();

    /// <inheritdoc />
    public Task<RateDecision> TryAcquireAsync(string key, long perMinute, long weight)
    {
        var (index, elapsed) = SlidingWindow.Position(clock.GetUtcNow());
        lock (_gate)
        {
            var estimate = SlidingWindow.Estimate(_counts.GetValueOrDefault((key, index - 1)), _counts.GetValueOrDefault((key, index)), elapsed);
            if (estimate + weight > perMinute)
            {
                return Task.FromResult(new RateDecision(false, (long)estimate, SlidingWindow.RetryAfter(elapsed)));
            }

            _counts[(key, index)] = _counts.GetValueOrDefault((key, index)) + weight;
            return Task.FromResult(new RateDecision(true, (long)(estimate + weight), TimeSpan.Zero));
        }
    }

    /// <inheritdoc />
    public Task<long> RecordBreachAsync(string key, TimeSpan window)
    {
        var now = clock.GetUtcNow();
        var updated = _breaches.AddOrUpdate(
            key,
            _ => (1, now + window),
            (_, current) => now < current.ResetAt ? (current.Count + 1, current.ResetAt) : (1, now + window));
        return Task.FromResult(updated.Count);
    }
}
