using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;

namespace Gateway.Routing.Handlers;

/// <summary>
/// Relays a backend's JSON-RPC error to the agent without anything the server wrote: the code is kept, the message is
/// replaced with a generic one for that code (a server's message can carry data or instructions and is never inspected),
/// and the only detail kept is the list of capabilities a <c>MissingRequiredClientCapability</c> error names, when it is
/// a short array of capability names (the agent needs them to retry).
/// </summary>
public static partial class BackendErrorRelay
{
    /// <summary>Most required capabilities relayed.</summary>
    public const int MaxRequiredCapabilities = 16;

    /// <summary>
    /// Builds the agent's error response.
    /// </summary>
    /// <param name="context">Request context (id, trace id).</param>
    /// <param name="error">The backend's <c>error</c> object.</param>
    /// <returns>The response.</returns>
    public static JsonRpcResponse Relay(GatewayContext context, JsonObject error)
    {
        var code = error["code"] is JsonValue c && c.TryGetValue<int>(out var parsed) ? parsed : JsonRpcConstants.InternalError;
        var data = new JsonObject { ["traceId"] = context.TraceId };
        if (code == GatewayErrorCodes.MissingRequiredClientCapability && RequiredCapabilities(error["data"]?["requiredCapabilities"]) is { } required)
        {
            data["requiredCapabilities"] = required;
        }

        return JsonRpcResponse.Failure(context.Request.Id, new JsonRpcError(code, MessageFor(code), data));
    }

    /// <summary>
    /// The generic message for a JSON-RPC error code.
    /// </summary>
    /// <param name="code">Error code.</param>
    /// <returns>The message.</returns>
    public static string MessageFor(int code) => code switch
    {
        JsonRpcConstants.InvalidParams => "The server rejected the request's parameters.",
        JsonRpcConstants.MethodNotFound => "The server does not support this request.",
        JsonRpcConstants.InvalidRequest => "The server rejected the request.",
        GatewayErrorCodes.MissingRequiredClientCapability => "The server requires client capabilities the request did not declare.",
        _ => "The server could not complete the request.",
    };

    /// <summary>
    /// The required capabilities when they are an array of capability names, or <c>null</c>.
    /// </summary>
    private static JsonArray? RequiredCapabilities(JsonNode? node)
    {
        if (node is not JsonArray items || items.Count is 0 or > MaxRequiredCapabilities) return null;
        var names = items.Select(i => i is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null).ToList();
        return names.All(n => n is not null && CapabilityName().IsMatch(n)) ? new JsonArray([.. names.Select(n => (JsonNode?)n)]) : null;
    }

    /// <summary>A capability name, e.g. <c>sampling</c> or <c>elicitation.url</c>.</summary>
    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_.-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CapabilityName();
}
