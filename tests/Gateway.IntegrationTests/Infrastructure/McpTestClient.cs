using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Gateway.IntegrationTests.Infrastructure;

/// <summary>
/// Minimal raw MCP client for precise protocol assertions (status codes, headers, error reasons) that a full SDK client
/// would hide.
/// </summary>
/// <param name="http">HTTP client for the gateway.</param>
/// <param name="actorToken">Agent token (<c>null</c> to omit).</param>
/// <param name="subjectToken">Human token (<c>null</c> to omit).</param>
public sealed class McpTestClient(HttpClient http, string? actorToken, string? subjectToken)
{
    private int _nextId;

    /// <summary>Session id from <c>initialize</c>.</summary>
    public string? SessionId { get; set; }

    /// <summary>Negotiated protocol version.</summary>
    public string? ProtocolVersion { get; set; }

    /// <summary>Extra headers sent on every request (e.g. an approval token).</summary>
    public Dictionary<string, string> Headers { get; } = [];

    /// <summary>
    /// Performs the initialize handshake (initialize + notifications/initialized).
    /// </summary>
    /// <param name="requestedVersion">Version to request.</param>
    /// <returns>The initialize response.</returns>
    public async Task<McpReply> InitializeAsync(string requestedVersion = "2025-11-25")
    {
        var reply = await SendAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = requestedVersion,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "test-agent", ["version"] = "1.0" },
        });
        SessionId = reply.Headers.TryGetValues("Mcp-Session-Id", out var ids) ? ids.First() : null;
        ProtocolVersion = reply.Body?["result"]?["protocolVersion"]?.ToString();
        if (SessionId is not null) await SendAsync("notifications/initialized", null, notification: true);
        return reply;
    }

    /// <summary>
    /// Lists tools.
    /// </summary>
    /// <returns>The reply.</returns>
    public Task<McpReply> ListToolsAsync() => SendAsync("tools/list", new JsonObject());

    /// <summary>
    /// Calls a tool.
    /// </summary>
    /// <param name="name">Exposed tool name.</param>
    /// <param name="arguments">Arguments.</param>
    /// <returns>The reply.</returns>
    public Task<McpReply> CallToolAsync(string name, JsonObject arguments) =>
        SendAsync("tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments });

    /// <summary>
    /// Sends a JSON-RPC request or notification.
    /// </summary>
    /// <param name="method">Method.</param>
    /// <param name="parameters">Params.</param>
    /// <param name="notification">Send as a notification (no id).</param>
    /// <param name="cancellationToken">Cancels the request (the agent closing the connection).</param>
    /// <returns>The reply.</returns>
    public Task<McpReply> SendAsync(string method, JsonObject? parameters, bool notification = false, CancellationToken cancellationToken = default)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (!notification) message["id"] = Interlocked.Increment(ref _nextId);
        if (parameters is not null) message["params"] = parameters;
        return SendRawAsync(HttpMethod.Post, message.ToJsonString(), cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Sends a raw body with the client's credentials and session headers.
    /// </summary>
    /// <param name="method">HTTP method.</param>
    /// <param name="body">Body text, if any.</param>
    /// <param name="accept">Accept header value.</param>
    /// <param name="origin">Origin header value, if any.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The reply.</returns>
    public async Task<McpReply> SendRawAsync(HttpMethod method, string? body, string accept = "application/json, text/event-stream", string? origin = null, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(method, "/mcp");
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.Accept.Clear();
        request.Headers.TryAddWithoutValidation("Accept", accept);
        if (actorToken is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", actorToken);
        if (subjectToken is not null) request.Headers.TryAddWithoutValidation("X-Subject-Token", subjectToken);
        if (SessionId is not null) request.Headers.TryAddWithoutValidation("Mcp-Session-Id", SessionId);
        if (ProtocolVersion is not null) request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", ProtocolVersion);
        if (origin is not null) request.Headers.TryAddWithoutValidation("Origin", origin);
        foreach (var (name, value) in Headers) request.Headers.TryAddWithoutValidation(name, value);

        using var response = await http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync();
        return new McpReply(response.StatusCode, Parse(text), response.Headers, text);
    }

    /// <summary>
    /// Parses a JSON body, or the last <c>data:</c> line of an SSE body (servers may answer a POST either way).
    /// </summary>
    /// <param name="text">Body text.</param>
    /// <returns>The JSON-RPC message, or <c>null</c> for an empty body.</returns>
    internal static JsonObject? Parse(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        if (text.TrimStart().StartsWith('{')) return JsonNode.Parse(text) as JsonObject;

        var data = text.Split('\n').Where(l => l.StartsWith("data:", StringComparison.Ordinal)).LastOrDefault();
        return data is null ? null : JsonNode.Parse(data["data:".Length..]) as JsonObject;
    }
}

/// <summary>
/// A gateway reply.
/// </summary>
/// <param name="Status">HTTP status.</param>
/// <param name="Body">JSON body, if any.</param>
/// <param name="Headers">Response headers.</param>
/// <param name="Text">Raw response text (every event of a streamed response).</param>
public sealed record McpReply(HttpStatusCode Status, JsonObject? Body, HttpResponseHeaders Headers, string? Text = null)
{
    /// <summary>The <c>error.data.reason</c> value, if any.</summary>
    public string? Reason => Body?["error"]?["data"]?["reason"]?.ToString();

    /// <summary>The <c>result</c> object, if any.</summary>
    public JsonNode? Result => Body?["result"];
}
