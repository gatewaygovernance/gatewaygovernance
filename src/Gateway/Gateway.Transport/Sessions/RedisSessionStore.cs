using System.Text.Json;
using Gateway.Core;
using Gateway.Core.Sessions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Gateway.Transport.Sessions;

/// <summary>
/// Redis-backed session store so any replica can serve any session and sessions survive rolling upgrades (MG-O01).
/// Keys are session-id hashes; entries expire with the session's idle/absolute lifetime.
/// </summary>
/// <param name="redis">Redis connection.</param>
/// <param name="options">Gateway options.</param>
/// <param name="clock">Time source.</param>
public sealed class RedisSessionStore(IConnectionMultiplexer redis, IOptions<GatewayOptions> options, TimeProvider clock) : ISessionStore
{
    /// <summary>
    /// Redis key for a session hash.
    /// </summary>
    /// <param name="idHash">Session id hash.</param>
    /// <returns>The key.</returns>
    public static string Key(string idHash) => $"gw:session:{idHash}";

    /// <inheritdoc />
    public Task SaveAsync(GatewaySession session, CancellationToken cancellationToken) =>
        redis.GetDatabase().StringSetAsync(
            Key(session.IdHash),
            JsonSerializer.Serialize(session),
            SessionLifetime.TimeToLive(session, options.Value, clock.GetUtcNow()));

    /// <inheritdoc />
    public async Task<GatewaySession?> FindAsync(string idHash, CancellationToken cancellationToken)
    {
        var value = await redis.GetDatabase().StringGetAsync(Key(idHash));
        return value.HasValue ? JsonSerializer.Deserialize<GatewaySession>(value.ToString()) : null;
    }

    /// <inheritdoc />
    public Task DeleteAsync(string idHash, CancellationToken cancellationToken) =>
        redis.GetDatabase().KeyDeleteAsync(Key(idHash));
}
