namespace Platform.State.RateLimiting;

/// <summary>
/// Outcome of a rate check.
/// </summary>
/// <param name="Allowed">Whether the call may proceed (and was counted).</param>
/// <param name="Observed">Estimated calls in the last minute, including this one when allowed.</param>
/// <param name="RetryAfter">Suggested wait when refused.</param>
public sealed record RateDecision(bool Allowed, long Observed, TimeSpan RetryAfter);

/// <summary>
/// Distributed sliding-window rate limiter (one-minute window) plus a breach counter.
/// </summary>
public interface IRateLimiter
{
    /// <summary>
    /// Counts a call against a key if it fits under the ceiling.
    /// </summary>
    /// <param name="key">Counter key (agent, or agent + tool).</param>
    /// <param name="perMinute">Ceiling.</param>
    /// <returns>The decision.</returns>
    Task<RateDecision> TryAcquireAsync(string key, int perMinute) => TryAcquireAsync(key, perMinute, 1);

    /// <summary>
    /// Counts a weighted amount (e.g. tokens) against a key if it fits under the ceiling.
    /// </summary>
    /// <param name="key">Counter key.</param>
    /// <param name="perMinute">Ceiling, in the same unit as <paramref name="weight"/>.</param>
    /// <param name="weight">Amount this call counts for.</param>
    /// <returns>The decision.</returns>
    Task<RateDecision> TryAcquireAsync(string key, long perMinute, long weight);

    /// <summary>
    /// Records a breach and returns the number of breaches in the window.
    /// </summary>
    /// <param name="key">Breach key (agent).</param>
    /// <param name="window">Counting window.</param>
    /// <returns>Breaches in the window, including this one.</returns>
    Task<long> RecordBreachAsync(string key, TimeSpan window);
}

/// <summary>
/// Sliding-window arithmetic shared by implementations: the previous one-minute window is weighted by how much of it
/// still overlaps the last 60 seconds.
/// </summary>
public static class SlidingWindow
{
    /// <summary>Window length.</summary>
    public static readonly TimeSpan Length = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Returns the current window index and the elapsed fraction of it.
    /// </summary>
    /// <param name="now">Current time.</param>
    /// <returns>Index and fraction.</returns>
    public static (long Index, double Elapsed) Position(DateTimeOffset now)
    {
        var seconds = now.ToUnixTimeMilliseconds() / 1000.0;
        var index = (long)(seconds / Length.TotalSeconds);
        return (index, (seconds - (index * Length.TotalSeconds)) / Length.TotalSeconds);
    }

    /// <summary>
    /// Estimates calls in the trailing minute.
    /// </summary>
    /// <param name="previous">Count in the previous window.</param>
    /// <param name="current">Count in the current window.</param>
    /// <param name="elapsed">Elapsed fraction of the current window.</param>
    /// <returns>Estimated calls.</returns>
    public static double Estimate(long previous, long current, double elapsed) => (previous * (1 - elapsed)) + current;

    /// <summary>
    /// Time until the current window rolls over.
    /// </summary>
    /// <param name="elapsed">Elapsed fraction.</param>
    /// <returns>Suggested retry delay (at least one second).</returns>
    public static TimeSpan RetryAfter(double elapsed) => TimeSpan.FromSeconds(Math.Max(1, Math.Ceiling((1 - elapsed) * Length.TotalSeconds)));
}
