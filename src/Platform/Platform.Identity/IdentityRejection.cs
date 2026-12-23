namespace Platform.Identity;

/// <summary>
/// Thrown by token validation to refuse a token. Implementations fail closed: any doubt is a rejection. Each gateway
/// converts it into its own wire error, keeping the status, reason and message.
/// </summary>
public sealed class IdentityRejection : Exception
{
    /// <summary>
    /// Creates a rejection.
    /// </summary>
    /// <param name="httpStatus">HTTP status: 401, 403 or 503.</param>
    /// <param name="reason">Machine-readable reason (see <see cref="IdentityReasons"/>).</param>
    /// <param name="message">Human-readable message (never contains tokens or claim values).</param>
    private IdentityRejection(int httpStatus, string reason, string message)
        : base(message)
    {
        HttpStatus = httpStatus;
        Reason = reason;
    }

    /// <summary>HTTP status.</summary>
    public int HttpStatus { get; }

    /// <summary>Machine-readable reason.</summary>
    public string Reason { get; }

    /// <summary>
    /// 401: the token is missing, invalid or not trusted.
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <param name="message">Message.</param>
    /// <returns>The rejection.</returns>
    public static IdentityRejection Unauthorized(string reason, string message) => new(401, reason, message);

    /// <summary>
    /// 403: the token is valid but not acceptable here (scopes, environment, replay).
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <param name="message">Message.</param>
    /// <returns>The rejection.</returns>
    public static IdentityRejection Forbidden(string reason, string message) => new(403, reason, message);

    /// <summary>
    /// 503: the issuer's metadata or a replay store is unavailable, so no safe decision is possible (fail closed).
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <param name="message">Message.</param>
    /// <returns>The rejection.</returns>
    public static IdentityRejection Unavailable(string reason, string message) => new(503, reason, message);
}
