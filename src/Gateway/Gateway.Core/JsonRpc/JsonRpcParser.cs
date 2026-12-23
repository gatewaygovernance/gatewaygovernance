using System.Text.Json;
using System.Text.Json.Nodes;

namespace Gateway.Core.JsonRpc;

/// <summary>
/// Outcome of parsing an inbound JSON-RPC message.
/// </summary>
/// <param name="Request">The request or notification, when the body is one.</param>
/// <param name="IsClientResponse">Whether the body is a response from the client (to a server request).</param>
/// <param name="Error">Parse/validation error to return, when invalid.</param>
public sealed record ParsedMessage(JsonRpcRequest? Request, bool IsClientResponse, JsonRpcResponse? Error);

/// <summary>
/// Strict parser for single JSON-RPC 2.0 messages. Batches (JSON arrays) are rejected: the supported MCP revisions
/// (2025-06-18 and later) removed batching, and a single-message model keeps per-call authorization unambiguous.
/// </summary>
public static class JsonRpcParser
{
    /// <summary>
    /// Parses a message body.
    /// </summary>
    /// <param name="body">UTF-8 JSON text.</param>
    /// <returns>The parsed message or an error response.</returns>
    public static ParsedMessage Parse(string body)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(body, documentOptions: new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException)
        {
            return Invalid(null, JsonRpcConstants.ParseError, "Parse error.");
        }

        if (node is JsonArray) return Invalid(null, JsonRpcConstants.InvalidRequest, "JSON-RPC batching is not supported.");
        if (node is not JsonObject message) return Invalid(null, JsonRpcConstants.InvalidRequest, "A JSON-RPC message must be an object.");

        var id = message["id"];
        if (message["jsonrpc"]?.GetValueKind() != JsonValueKind.String || message["jsonrpc"]!.GetValue<string>() != JsonRpcConstants.Version)
        {
            return Invalid(id, JsonRpcConstants.InvalidRequest, "jsonrpc must be \"2.0\".");
        }

        if (id is not null && id.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Number))
        {
            return Invalid(null, JsonRpcConstants.InvalidRequest, "id must be a string or number.");
        }

        if (message.ContainsKey("result") || message.ContainsKey("error"))
        {
            return new ParsedMessage(null, true, null);
        }

        if (message["method"] is not JsonValue methodNode || methodNode.GetValueKind() != JsonValueKind.String)
        {
            return Invalid(id, JsonRpcConstants.InvalidRequest, "method is required.");
        }

        var parameters = message["params"];
        if (parameters is not null and not JsonObject)
        {
            return Invalid(id, JsonRpcConstants.InvalidParams, "params must be an object.");
        }

        return new ParsedMessage(new JsonRpcRequest(id?.DeepClone(), methodNode.GetValue<string>(), (JsonObject?)parameters?.DeepClone()), false, null);
    }

    /// <summary>
    /// Builds an invalid-message result.
    /// </summary>
    private static ParsedMessage Invalid(JsonNode? id, int code, string message) =>
        new(null, false, JsonRpcResponse.Failure(id?.DeepClone(), new JsonRpcError(code, message)));
}
