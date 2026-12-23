using System.Collections.Concurrent;
using System.Text.Json;
using Gateway.Core;
using Gateway.Core.Sessions;
using Microsoft.Extensions.Options;

namespace Gateway.Transport.Sessions;

/// <summary>
/// Process-local session store for single-instance development and tests. Sessions are stored and returned as
/// serialized copies, exactly like the Redis store, so concurrent requests on one session never share mutable state.
/// </summary>
/// <param name="options">Gateway options.</param>
/// <param name="clock">Time source.</param>
public sealed class InMemorySessionStore(IOptions<GatewayOptions> options, TimeProvider clock) : ISessionStore
{
    private readonly ConcurrentDictionary<string, string> _sessions = new();

    /// <inheritdoc />
    public Task SaveAsync(GatewaySession session, CancellationToken cancellationToken)
    {
        _sessions[session.IdHash] = JsonSerializer.Serialize(session);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<GatewaySession?> FindAsync(string idHash, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(idHash, out var json)) return Task.FromResult<GatewaySession?>(null);

        var session = JsonSerializer.Deserialize<GatewaySession>(json)!;
        if (SessionLifetime.IsAlive(session, options.Value, clock.GetUtcNow())) return Task.FromResult<GatewaySession?>(session);

        _sessions.TryRemove(idHash, out _);
        return Task.FromResult<GatewaySession?>(null);
    }

    /// <inheritdoc />
    public Task DeleteAsync(string idHash, CancellationToken cancellationToken)
    {
        _sessions.TryRemove(idHash, out _);
        return Task.CompletedTask;
    }
}
