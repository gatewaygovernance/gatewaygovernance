using StackExchange.Redis;

namespace Platform.State.RateLimiting;

/// <summary>
/// Redis sliding-window counter. The check-and-increment runs as one Lua script, so concurrent calls on many replicas
/// cannot overshoot the ceiling. Keys share a hash tag so they live in one cluster slot.
/// </summary>
/// <param name="redis">Redis connection.</param>
/// <param name="clock">Time source.</param>
public sealed class RedisRateLimiter(IConnectionMultiplexer redis, TimeProvider clock) : IRateLimiter
{
    private const string Script = """
        local current = tonumber(redis.call('GET', KEYS[1]) or '0')
        local previous = tonumber(redis.call('GET', KEYS[2]) or '0')
        local estimate = previous * (1 - tonumber(ARGV[2])) + current
        local weight = tonumber(ARGV[3])
        if estimate + weight > tonumber(ARGV[1]) then
          return {0, math.floor(estimate)}
        end
        redis.call('INCRBY', KEYS[1], weight)
        redis.call('EXPIRE', KEYS[1], 120)
        return {1, math.floor(estimate + weight)}
        """;

    /// <inheritdoc />
    public async Task<RateDecision> TryAcquireAsync(string key, long perMinute, long weight)
    {
        var (index, elapsed) = SlidingWindow.Position(clock.GetUtcNow());
        var result = (RedisResult[])(await redis.GetDatabase().ScriptEvaluateAsync(
            Script,
            [$"gw:rl:{{{key}}}:{index}", $"gw:rl:{{{key}}}:{index - 1}"],
            [perMinute, elapsed, weight]))!;
        var allowed = (long)result[0] == 1;
        return new RateDecision(allowed, (long)result[1], allowed ? TimeSpan.Zero : SlidingWindow.RetryAfter(elapsed));
    }

    /// <inheritdoc />
    public async Task<long> RecordBreachAsync(string key, TimeSpan window)
    {
        var database = redis.GetDatabase();
        var redisKey = $"gw:rl:breaches:{key}";
        var count = await database.StringIncrementAsync(redisKey);
        if (count == 1) await database.KeyExpireAsync(redisKey, window);
        return count;
    }
}
