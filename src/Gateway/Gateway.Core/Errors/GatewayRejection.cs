using System.Text.Json.Nodes;
using Gateway.Core.JsonRpc;
using Platform.Identity;

namespace Gateway.Core.Errors;

/// <summary>
/// Thrown by a pipeline stage to refuse a request. Converted by the transport into an HTTP status plus a JSON-RPC error
/// whose <c>data</c> carries the machine-readable reason and the trace id.
/// </summary>
public sealed class GatewayRejection : Exception
{
    /// <summary>
    /// Creates a rejection.
    /// </summary>
    /// <param name="httpStatus">HTTP status to return.</param>
    /// <param name="code">JSON-RPC error code (see <see cref="GatewayErrorCodes"/>).</param>
    /// <param name="reason">Machine-readable reason (see <see cref="GatewayReasons"/>).</param>
    /// <param name="message">Human-readable message (never contains tokens or payload data).</param>
    public GatewayRejection(int httpStatus, int code, string reason, string message)
        : base(message)
    {
        HttpStatus = httpStatus;
        Code = code;
        Reason = reason;
    }

    /// <summary>HTTP status.</summary>
    public int HttpStatus { get; }

    /// <summary>JSON-RPC error code.</summary>
    public int Code { get; }

    /// <summary>Machine-readable reason.</summary>
    public string Reason { get; }

    /// <summary>Suggested retry delay, sent as <c>Retry-After</c> (rate limiting).</summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>Additional error data fields defined by the MCP specification (e.g. <c>supported</c> versions).</summary>
    public JsonObject? ErrorData { get; init; }

    /// <summary>
    /// 401: identity missing or invalid.
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <param name="message">Message.</param>
    /// <returns>The rejection.</returns>
    public static GatewayRejection Unauthorized(string reason, string message) => new(401, GatewayErrorCodes.Unauthorized, reason, message);

    /// <summary>
    /// 403: authenticated but not permitted.
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <param name="message">Message.</param>
    /// <returns>The rejection.</returns>
    public static GatewayRejection Forbidden(string reason, string message) => new(403, GatewayErrorCodes.Forbidden, reason, message);

    /// <summary>
    /// 403: the tool result was withheld by response-path inspection.
    /// </summary>
    /// <param name="message">Message (content-free).</param>
    /// <returns>The rejection.</returns>
    public static GatewayRejection InspectionBlocked(string message) => new(403, GatewayErrorCodes.InspectionBlocked, GatewayReasons.InspectionBlocked, message);

    /// <summary>
    /// 400 <c>HeaderMismatch</c> (MCP 2026-07-28): a mirrored request header is missing, malformed or differs from the
    /// body. Intermediaries route and enforce on headers while servers act on the body, so they must agree.
    /// </summary>
    /// <param name="message">Which header failed (never a value).</param>
    /// <returns>The rejection.</returns>
    public static GatewayRejection HeaderMismatch(string message) => new(400, GatewayErrorCodes.HeaderMismatch, GatewayReasons.HeaderMismatch, message);

    /// <summary>
    /// 503: a dependency needed for a safe decision is unavailable (fail closed).
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <param name="message">Message.</param>
    /// <returns>The rejection.</returns>
    public static GatewayRejection Unavailable(string reason, string message) => new(503, GatewayErrorCodes.Unavailable, reason, message);

    /// <summary>
    /// Converts a refusal from the identity layer, keeping its status, reason and message.
    /// </summary>
    /// <param name="rejection">The identity rejection.</param>
    /// <returns>The rejection.</returns>
    public static GatewayRejection From(IdentityRejection rejection) => rejection.HttpStatus switch
    {
        401 => Unauthorized(rejection.Reason, rejection.Message),
        403 => Forbidden(rejection.Reason, rejection.Message),
        _ => Unavailable(rejection.Reason, rejection.Message),
    };

    /// <summary>
    /// Builds the JSON-RPC error response for this rejection.
    /// </summary>
    /// <param name="id">Request id.</param>
    /// <param name="traceId">Trace id for correlation with audit records.</param>
    /// <returns>The response.</returns>
    public JsonRpcResponse ToResponse(JsonNode? id, string traceId)
    {
        var data = ErrorData?.DeepClone() as JsonObject ?? new JsonObject();
        data["reason"] = Reason;
        data["traceId"] = traceId;
        return JsonRpcResponse.Failure(id, new JsonRpcError(Code, Message, data));
    }
}
