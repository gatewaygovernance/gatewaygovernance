using Platform.Identity;

namespace LlmGateway.Pipeline.Errors;

/// <summary>
/// Thrown by a stage to refuse a call. The inbound surface writes it in the provider-compatible error shape, with the
/// reason as the error code. Messages never contain prompts, completions or credentials.
/// </summary>
public sealed class LlmRejection : Exception
{
    /// <summary>
    /// Creates a rejection.
    /// </summary>
    /// <param name="status">HTTP status.</param>
    /// <param name="reason">Reason (see <see cref="LlmReasons"/>).</param>
    /// <param name="message">Human-readable message.</param>
    public LlmRejection(int status, string reason, string message)
        : base(message)
    {
        Status = status;
        Reason = reason;
    }

    /// <summary>HTTP status.</summary>
    public int Status { get; }

    /// <summary>Machine-readable reason.</summary>
    public string Reason { get; }

    /// <summary>Suggested wait, sent as <c>Retry-After</c>.</summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>
    /// 400: the request is not acceptable.
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <param name="message">Message.</param>
    /// <returns>The rejection.</returns>
    public static LlmRejection Invalid(string reason, string message) => new(400, reason, message);

    /// <summary>
    /// 401: the credential is missing or invalid.
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <param name="message">Message.</param>
    /// <returns>The rejection.</returns>
    public static LlmRejection Unauthorized(string reason, string message) => new(401, reason, message);

    /// <summary>
    /// 403: authenticated but not permitted.
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <param name="message">Message.</param>
    /// <returns>The rejection.</returns>
    public static LlmRejection Forbidden(string reason, string message) => new(403, reason, message);

    /// <summary>
    /// 429: a ceiling or budget was reached.
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <param name="message">Message.</param>
    /// <param name="retryAfter">Suggested wait.</param>
    /// <returns>The rejection.</returns>
    public static LlmRejection Limited(string reason, string message, TimeSpan? retryAfter = null) => new(429, reason, message) { RetryAfter = retryAfter };

    /// <summary>
    /// 502: the provider failed.
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <param name="message">Message.</param>
    /// <returns>The rejection.</returns>
    public static LlmRejection BadGateway(string reason, string message) => new(502, reason, message);

    /// <summary>
    /// 503: a dependency needed for a safe decision is unavailable (fail closed).
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <param name="message">Message.</param>
    /// <returns>The rejection.</returns>
    public static LlmRejection Unavailable(string reason, string message) => new(503, reason, message);

    /// <summary>
    /// Converts a refusal from the shared identity layer, keeping its status, reason and message.
    /// </summary>
    /// <param name="rejection">The identity rejection.</param>
    /// <returns>The rejection.</returns>
    public static LlmRejection From(IdentityRejection rejection) => new(rejection.HttpStatus, rejection.Reason, rejection.Message);
}
