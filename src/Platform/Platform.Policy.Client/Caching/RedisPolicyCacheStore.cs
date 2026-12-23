using System.Text.Json;
using Platform.Security.Hashing;
using StackExchange.Redis;

namespace Platform.Policy.Client.Caching;

/// <summary>
/// Redis L2 policy cache. Entries are keyed by a hash of the principal; per-agent and global index sets allow
/// targeted invalidation, and a pub/sub channel tells every replica to drop its L1 entries.
/// </summary>
public sealed class RedisPolicyCacheStore : IPolicyCacheStore
{
    /// <summary>Pub/sub channel for invalidations.</summary>
    public static readonly RedisChannel Channel = RedisChannel.Literal("gw:policy:invalidate");

    private const string AllIndex = "gw:policy:all";
    private const string Everything = "*";
    private readonly IConnectionMultiplexer _redis;

    /// <summary>
    /// Creates the store and subscribes to invalidation broadcasts.
    /// </summary>
    /// <param name="redis">Redis connection.</param>
    public RedisPolicyCacheStore(IConnectionMultiplexer redis)
    {
        _redis = redis;
        _redis.GetSubscriber().Subscribe(Channel, (_, message) =>
            Invalidated?.Invoke(message == Everything ? null : Guid.Parse(message.ToString())));
    }

    /// <inheritdoc />
    public event Action<Guid?>? Invalidated;

    /// <inheritdoc />
    public async Task<CachedPolicy?> GetAsync(string principalId, CancellationToken cancellationToken)
    {
        var value = await _redis.GetDatabase().StringGetAsync(EntryKey(principalId));
        return value.HasValue ? JsonSerializer.Deserialize<CachedPolicy>(value.ToString()) : null;
    }

    /// <inheritdoc />
    public async Task SetAsync(string principalId, CachedPolicy entry, TimeSpan ttl, CancellationToken cancellationToken)
    {
        var key = EntryKey(principalId);
        var batch = _redis.GetDatabase().CreateBatch();
        var writes = new List<Task>
        {
            batch.StringSetAsync(key, JsonSerializer.Serialize(entry), ttl),
            batch.SetAddAsync(AllIndex, key),
        };
        if (entry.Policy is { } policy) writes.Add(batch.SetAddAsync(AgentIndex(policy.AgentId), key));
        batch.Execute();
        await Task.WhenAll(writes);
    }

    /// <inheritdoc />
    public async Task InvalidateAgentAsync(Guid agentId, CancellationToken cancellationToken)
    {
        await DeleteIndexedAsync(AgentIndex(agentId));
        await _redis.GetSubscriber().PublishAsync(Channel, agentId.ToString());
    }

    /// <inheritdoc />
    public async Task InvalidateAllAsync(CancellationToken cancellationToken)
    {
        await DeleteIndexedAsync(AllIndex);
        await _redis.GetSubscriber().PublishAsync(Channel, Everything);
    }

    /// <summary>
    /// Deletes every entry listed in an index set, and the set itself.
    /// </summary>
    private async Task DeleteIndexedAsync(string index)
    {
        var database = _redis.GetDatabase();
        var keys = await database.SetMembersAsync(index);
        await database.KeyDeleteAsync([.. keys.Select(k => (RedisKey)k.ToString()), index]);
    }

    /// <summary>
    /// Entry key for a principal (hashed, so principals are not readable from key names).
    /// </summary>
    private static string EntryKey(string principalId) => $"gw:policy:{Sha256Hex.Of(principalId)}";

    /// <summary>
    /// Index key listing an agent's entries.
    /// </summary>
    private static string AgentIndex(Guid agentId) => $"gw:policy:agent:{agentId}";
}
