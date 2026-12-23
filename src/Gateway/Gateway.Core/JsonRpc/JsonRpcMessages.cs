using System.Text.Json.Nodes;

namespace Gateway.Core.JsonRpc;

/// <summary>
/// A JSON-RPC 2.0 request or notification received from an agent or sent to a backend MCP server.
/// </summary>
/// <param name="Id">Request id (string or number); <c>null</c> for notifications.</param>
/// <param name="Method">Method name, e.g. <c>tools/call</c>.</param>
/// <param name="Params">Parameters object, if any.</param>
public sealed record JsonRpcRequest(JsonNode? Id, string Method, JsonObject? Params)
{
    /// <summary>
    /// Whether this is a notification (no id, no response expected).
    /// </summary>
    public bool IsNotification => Id is null;

    /// <summary>
    /// Serializes the request to a JSON object.
    /// </summary>
    /// <returns>The JSON object.</returns>
    public JsonObject ToJson()
    {
        var json = new JsonObject { ["jsonrpc"] = JsonRpcConstants.Version, ["method"] = Method };
        if (Id is not null) json["id"] = Id.DeepClone();
        if (Params is not null) json["params"] = Params.DeepClone();
        return json;
    }
}

/// <summary>
/// A JSON-RPC 2.0 error object.
/// </summary>
/// <param name="Code">Error code.</param>
/// <param name="Message">Short description.</param>
/// <param name="Data">Optional structured data (machine-readable reason, trace id).</param>
public sealed record JsonRpcError(int Code, string Message, JsonNode? Data = null);

/// <summary>
/// A JSON-RPC 2.0 response: exactly one of <see cref="Result"/> or <see cref="Error"/> is set.
/// </summary>
/// <param name="Id">Id of the request being answered (<c>null</c> when the request could not be parsed).</param>
/// <param name="Result">Result on success.</param>
/// <param name="Error">Error on failure.</param>
public sealed record JsonRpcResponse(JsonNode? Id, JsonNode? Result, JsonRpcError? Error)
{
    /// <summary>
    /// Creates a success response.
    /// </summary>
    /// <param name="id">Request id.</param>
    /// <param name="result">Result.</param>
    /// <returns>The response.</returns>
    public static JsonRpcResponse Success(JsonNode? id, JsonNode result) => new(id, result, null);

    /// <summary>
    /// Creates an error response.
    /// </summary>
    /// <param name="id">Request id.</param>
    /// <param name="error">Error.</param>
    /// <returns>The response.</returns>
    public static JsonRpcResponse Failure(JsonNode? id, JsonRpcError error) => new(id, null, error);

    /// <summary>
    /// Serializes the response to a JSON object.
    /// </summary>
    /// <returns>The JSON object.</returns>
    public JsonObject ToJson()
    {
        var json = new JsonObject { ["jsonrpc"] = JsonRpcConstants.Version, ["id"] = Id?.DeepClone() };
        if (Error is not null)
        {
            var error = new JsonObject { ["code"] = Error.Code, ["message"] = Error.Message };
            if (Error.Data is not null) error["data"] = Error.Data.DeepClone();
            json["error"] = error;
        }
        else
        {
            json["result"] = Result?.DeepClone() ?? new JsonObject();
        }

        return json;
    }
}

/// <summary>
/// JSON-RPC protocol constants.
/// </summary>
public static class JsonRpcConstants
{
    /// <summary>Protocol version string.</summary>
    public const string Version = "2.0";

    /// <summary>Invalid JSON was received.</summary>
    public const int ParseError = -32700;

    /// <summary>The JSON is not a valid request object.</summary>
    public const int InvalidRequest = -32600;

    /// <summary>The method does not exist or is not exposed by the gateway.</summary>
    public const int MethodNotFound = -32601;

    /// <summary>Invalid method parameters.</summary>
    public const int InvalidParams = -32602;

    /// <summary>Internal error.</summary>
    public const int InternalError = -32603;
}
