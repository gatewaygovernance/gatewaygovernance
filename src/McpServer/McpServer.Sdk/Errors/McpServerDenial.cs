using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Platform.Audit;
using Platform.Identity;

namespace McpServer.Sdk.Errors;

/// <summary>
/// A refusal by a security primitive (structured denial, MS-F10). It becomes a JSON-RPC error whose <c>data</c> carries
/// the reason and its class, with the HTTP status that matches, and it is audited. Messages never contain tokens,
/// claim values or tool content.
/// </summary>
public sealed class McpServerDenial : Exception
{
    /// <summary>JSON-RPC code: caller identity missing or invalid (as the gateway).</summary>
    public const int UnauthorizedCode = -31001;

    /// <summary>JSON-RPC code: caller authenticated but not permitted.</summary>
    public const int ForbiddenCode = -31003;

    /// <summary>JSON-RPC code: rate limit exhausted.</summary>
    public const int RateLimitedCode = -31029;

    /// <summary>JSON-RPC code: a dependency needed to decide safely is unavailable (fail closed).</summary>
    public const int UnavailableCode = -31050;

    /// <summary>JSON-RPC code: the request is malformed.</summary>
    public const int InvalidRequestCode = -32600;

    /// <summary>
    /// Creates a denial.
    /// </summary>
    /// <param name="status">HTTP status.</param>
    /// <param name="code">JSON-RPC error code.</param>
    /// <param name="reason">Machine-readable reason (<see cref="McpServerReasons"/>).</param>
    /// <param name="message">Human-readable message.</param>
    /// <param name="retryAfter">Delay before a retry may succeed (rate limits).</param>
    public McpServerDenial(int status, int code, string reason, string message, TimeSpan? retryAfter = null)
        : base(message)
    {
        Status = status;
        Code = code;
        Reason = reason;
        RetryAfter = retryAfter;
    }

    /// <summary>HTTP status.</summary>
    public int Status { get; }

    /// <summary>JSON-RPC error code.</summary>
    public int Code { get; }

    /// <summary>Machine-readable reason.</summary>
    public string Reason { get; }

    /// <summary>Delay before a retry may succeed.</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>The reason's class.</summary>
    public string Class => McpServerReasonClasses.ClassOf(Reason);

    /// <summary>The audit decision: <c>throttle</c> for a rate limit, <c>error</c> when no safe decision was possible, else <c>deny</c>.</summary>
    public string Decision => Status == StatusCodes.Status429TooManyRequests ? AuditDecisions.Throttle : Status >= 500 ? AuditDecisions.Error : AuditDecisions.Deny;

    /// <summary>
    /// 401: the caller's identity is missing or invalid.
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <param name="message">Message.</param>
    /// <returns>The denial.</returns>
    public static McpServerDenial Unauthorized(string reason, string message) => new(StatusCodes.Status401Unauthorized, UnauthorizedCode, reason, message);

    /// <summary>
    /// 403: the caller is known but not permitted.
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <param name="message">Message.</param>
    /// <returns>The denial.</returns>
    public static McpServerDenial Forbidden(string reason, string message) => new(StatusCodes.Status403Forbidden, ForbiddenCode, reason, message);

    /// <summary>
    /// 503: no safe decision is possible (fail closed).
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <param name="message">Message.</param>
    /// <returns>The denial.</returns>
    public static McpServerDenial Unavailable(string reason, string message) => new(StatusCodes.Status503ServiceUnavailable, UnavailableCode, reason, message);

    /// <summary>
    /// 400: the request is not a well-formed MCP request.
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <param name="message">Message.</param>
    /// <returns>The denial.</returns>
    public static McpServerDenial Invalid(string reason, string message) => new(StatusCodes.Status400BadRequest, InvalidRequestCode, reason, message);

    /// <summary>
    /// Converts a token validation rejection, keeping its status and reason.
    /// </summary>
    /// <param name="rejection">Rejection.</param>
    /// <returns>The denial.</returns>
    public static McpServerDenial From(IdentityRejection rejection) => rejection.HttpStatus switch
    {
        StatusCodes.Status401Unauthorized => Unauthorized(rejection.Reason, rejection.Message),
        StatusCodes.Status503ServiceUnavailable => Unavailable(rejection.Reason, rejection.Message),
        _ => Forbidden(rejection.Reason, rejection.Message),
    };

    /// <summary>
    /// Builds the JSON-RPC error response body.
    /// </summary>
    /// <param name="id">Request id, if the request had one.</param>
    /// <returns>The response.</returns>
    public JsonObject ToJsonRpc(JsonNode? id) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject
        {
            ["code"] = Code,
            ["message"] = Message,
            ["data"] = new JsonObject { ["reason"] = Reason, ["class"] = Class },
        },
    };
}
