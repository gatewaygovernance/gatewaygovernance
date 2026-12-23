using System.Collections.Concurrent;
using StackExchange.Redis;

namespace Agent.Sdk.State;

/// <summary>
/// Where encrypted conversation blobs live: the platform state store (Redis) in deployments, memory in development and
/// tests. Agent processes hold no state of their own (AR-N02).
/// </summary>
public interface IStateBlobs
{
    /// <summary>
    /// Reads a blob.
    /// </summary>
    /// <param name="key">Key.</param>
    /// <returns>The blob, or <c>null</c>.</returns>
    Task<byte[]?> GetAsync(string key);

    /// <summary>
    /// Writes a blob and adds its key to an index, both expiring after the TTL.
    /// </summary>
    /// <param name="key">Key.</param>
    /// <param name="value">Blob.</param>
    /// <param name="index">Index key (one per person).</param>
    /// <param name="ttl">Lifetime.</param>
    /// <returns>A task completing when stored.</returns>
    Task SetAsync(string key, byte[] value, string index, TimeSpan ttl);

    /// <summary>
    /// Deletes every blob listed in an index, and the index.
    /// </summary>
    /// <param name="index">Index key.</param>
    /// <returns>How many blobs were deleted.</returns>
    Task<int> DeleteIndexAsync(string index);

    /// <summary>
    /// Lists the keys in an index.
    /// </summary>
    /// <param name="index">Index key.</param>
    /// <returns>The keys.</returns>
    Task<IReadOnlyList<string>> MembersAsync(string index);

    /// <summary>
    /// Removes one key from an index (the blob stays until it expires).
    /// </summary>
    /// <param name="index">Index key.</param>
    /// <param name="key">Key.</param>
    /// <returns>A task completing when removed.</returns>
    Task RemoveFromIndexAsync(string index, string key);
}

/// <summary>
/// Blobs in Redis, with a set per person as the index, so one request deletes everything held for them.
/// </summary>
/// <param name="redis">Redis connection.</param>
public sealed class RedisStateBlobs(IConnectionMultiplexer redis) : IStateBlobs
{
    /// <inheritdoc />
    public async Task<byte[]?> GetAsync(string key) => (byte[]?)await redis.GetDatabase().StringGetAsync(key);

    /// <inheritdoc />
    public async Task SetAsync(string key, byte[] value, string index, TimeSpan ttl)
    {
        var batch = redis.GetDatabase().CreateTransaction();
        _ = batch.StringSetAsync(key, value, ttl);
        _ = batch.SetAddAsync(index, key);
        _ = batch.KeyExpireAsync(index, ttl);
        await batch.ExecuteAsync();
    }

    /// <inheritdoc />
    public async Task<int> DeleteIndexAsync(string index)
    {
        var database = redis.GetDatabase();
        var keys = (await database.SetMembersAsync(index)).Select(k => (RedisKey)k.ToString()).ToArray();
        var deleted = keys.Length == 0 ? 0 : (int)await database.KeyDeleteAsync(keys);
        await database.KeyDeleteAsync(index);
        return deleted;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> MembersAsync(string index) =>
        [.. (await redis.GetDatabase().SetMembersAsync(index)).Select(m => m.ToString())];

    /// <inheritdoc />
    public Task RemoveFromIndexAsync(string index, string key) => redis.GetDatabase().SetRemoveAsync(index, key);
}

/// <summary>
/// Blobs in process memory (single instance; development and tests only).
/// </summary>
/// <param name="clock">Time source.</param>
public sealed class InMemoryStateBlobs(TimeProvider clock) : IStateBlobs
{
    private readonly ConcurrentDictionary<string, (byte[] Value, DateTimeOffset Expiry)> _blobs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _indexes = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task<byte[]?> GetAsync(string key) =>
        Task.FromResult(_blobs.TryGetValue(key, out var entry) && entry.Expiry > clock.GetUtcNow() ? entry.Value : null);

    /// <inheritdoc />
    public Task SetAsync(string key, byte[] value, string index, TimeSpan ttl)
    {
        _blobs[key] = (value, clock.GetUtcNow() + ttl);
        _indexes.GetOrAdd(index, _ => new(StringComparer.Ordinal))[key] = 0;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<int> DeleteIndexAsync(string index)
    {
        if (!_indexes.TryRemove(index, out var keys)) return Task.FromResult(0);
        return Task.FromResult(keys.Keys.Count(k => _blobs.TryRemove(k, out _)));
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> MembersAsync(string index) =>
        Task.FromResult<IReadOnlyList<string>>(_indexes.TryGetValue(index, out var keys) ? [.. keys.Keys] : []);

    /// <inheritdoc />
    public Task RemoveFromIndexAsync(string index, string key)
    {
        if (_indexes.TryGetValue(index, out var keys)) keys.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}
