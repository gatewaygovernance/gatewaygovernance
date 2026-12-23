using System.Text.Json;
using StackExchange.Redis;

namespace Platform.State.Enforcement;

/// <summary>
/// Redis-backed enforcement actions (EP-01). Every replica keeps a snapshot of all actions that is refreshed at most one
/// second after a change: immediately on the pub/sub notification, and by expiry otherwise. So a deny takes effect on
/// the next call across the fleet without a Redis round trip on every request.
/// </summary>
public sealed class RedisEnforcementStore : IEnforcementStore
{
    /// <summary>Pub/sub channel announcing changes.</summary>
    public static readonly RedisChannel Channel = RedisChannel.Literal("gw:enforcement:changed");

    private const string HashKey = "gw:enforcement";
    private const string GlobalField = "*";
    private static readonly TimeSpan SnapshotTtl = TimeSpan.FromSeconds(1);

    private readonly IConnectionMultiplexer _redis;
    private readonly TimeProvider _clock;
    private volatile Snapshot? _snapshot;

    /// <summary>
    /// Creates the store and subscribes to change notifications.
    /// </summary>
    /// <param name="redis">Redis connection.</param>
    /// <param name="clock">Time source.</param>
    public RedisEnforcementStore(IConnectionMultiplexer redis, TimeProvider clock)
    {
        _redis = redis;
        _clock = clock;
        _redis.GetSubscriber().Subscribe(Channel, (_, _) => _snapshot = null);
    }

    /// <inheritdoc />
    public async Task<EnforcementAction?> GetEffectiveAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var actions = await CurrentAsync();
        var now = _clock.GetUtcNow();
        if (actions.TryGetValue(GlobalField, out var global) && global.IsInForce(now)) return global;
        return actions.TryGetValue(agentId.ToString(), out var own) && own.IsInForce(now) ? own : null;
    }

    /// <inheritdoc />
    public async Task SetAsync(EnforcementAction action, CancellationToken cancellationToken)
    {
        var field = action.AgentId?.ToString() ?? GlobalField;
        var database = _redis.GetDatabase();
        if (action.Level == EnforcementLevel.Normal)
        {
            await database.HashDeleteAsync(HashKey, field);
        }
        else
        {
            await database.HashSetAsync(HashKey, field, JsonSerializer.Serialize(action));
        }

        _snapshot = null;
        await _redis.GetSubscriber().PublishAsync(Channel, field);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EnforcementAction>> ListAsync(CancellationToken cancellationToken) => [.. (await CurrentAsync()).Values];

    /// <summary>
    /// Returns the cached snapshot, reloading it when missing or older than <see cref="SnapshotTtl"/>.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, EnforcementAction>> CurrentAsync()
    {
        var now = _clock.GetUtcNow();
        if (_snapshot is { } cached && now < cached.ExpiresAt) return cached.Actions;

        var entries = await _redis.GetDatabase().HashGetAllAsync(HashKey);
        var actions = entries.ToDictionary(e => e.Name.ToString(), e => JsonSerializer.Deserialize<EnforcementAction>(e.Value.ToString())!);
        _snapshot = new Snapshot(actions, now + SnapshotTtl);
        return actions;
    }

    /// <summary>
    /// A point-in-time copy of all actions.
    /// </summary>
    /// <param name="Actions">Actions keyed by agent id (or <c>*</c>).</param>
    /// <param name="ExpiresAt">When the copy must be reloaded.</param>
    private sealed record Snapshot(IReadOnlyDictionary<string, EnforcementAction> Actions, DateTimeOffset ExpiresAt);
}
