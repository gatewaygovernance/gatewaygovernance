using Gateway.Core;

namespace Gateway.Core.Sessions;

/// <summary>
/// Idle and absolute session expiry rules shared by all session stores.
/// </summary>
public static class SessionLifetime
{
    /// <summary>
    /// Returns whether a session is still alive at the given time.
    /// </summary>
    /// <param name="session">Session.</param>
    /// <param name="options">Gateway options (timeouts).</param>
    /// <param name="now">Evaluation time.</param>
    /// <returns><c>true</c> when neither the idle nor the absolute lifetime has elapsed.</returns>
    public static bool IsAlive(GatewaySession session, GatewayOptions options, DateTimeOffset now) =>
        now - session.LastSeenAt < options.SessionIdleTimeout && now - session.CreatedAt < options.SessionMaxLifetime;

    /// <summary>
    /// Returns how long a store should keep the session after its last activity.
    /// </summary>
    /// <param name="session">Session.</param>
    /// <param name="options">Gateway options.</param>
    /// <param name="now">Current time.</param>
    /// <returns>Time to live (never negative).</returns>
    public static TimeSpan TimeToLive(GatewaySession session, GatewayOptions options, DateTimeOffset now)
    {
        var idle = options.SessionIdleTimeout;
        var absolute = session.CreatedAt + options.SessionMaxLifetime - now;
        var ttl = idle < absolute ? idle : absolute;
        return ttl > TimeSpan.Zero ? ttl : TimeSpan.FromSeconds(1);
    }
}
