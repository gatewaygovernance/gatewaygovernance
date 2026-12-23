using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Gateway.IntegrationTests.Infrastructure;

/// <summary>
/// Minimal raw client for the stateless MCP revision (2026-07-28): every request carries the protocol fields in
/// <c>_meta</c> and the mirrored headers (<c>MCP-Protocol-Version</c>, <c>Mcp-Method</c>, <c>Mcp-Name</c>). Each step
/// can be overridden to exercise the gateway's validation.
/// </summary>
/// <param name="http">HTTP client for the gateway.</param>
/// <param name="actorToken">Agent token.</param>
/// <param name="subjectToken">Human token.</param>
/// <param name="capabilities">Client capabilities declared on every request.</param>
public sealed class StatelessMcpClient(HttpClient http, string? actorToken, string? subjectToken, JsonObject? capabilities = null)
{
    /// <summary>The modern revision.</summary>
    public const string Version = "2026-07-28";

    private int _nextId;

    /// <summary>
    /// Calls <c>server/discover</c>.
    /// </summary>
    /// <returns>The reply.</returns>
    public Task<McpReply> DiscoverAsync() => SendAsync("server/discover", new JsonObject());

    /// <summary>
    /// Lists tools.
    /// </summary>
    /// <returns>The reply.</returns>
    public Task<McpReply> ListToolsAsync() => SendAsync("tools/list", new JsonObject());

    /// <summary>
    /// Calls a tool, mirroring <c>claimId</c> into <c>Mcp-Param-ClaimId</c> as the test catalog declares.
    /// </summary>
    /// <param name="name">Tool name.</param>
    /// <param name="arguments">Arguments.</param>
    /// <param name="extra">Additional parameters (e.g. <c>requestState</c>, <c>inputResponses</c>).</param>
    /// <returns>The reply.</returns>
    public Task<McpReply> CallToolAsync(string name, JsonObject arguments, JsonObject? extra = null)
    {
        var parameters = new JsonObject { ["name"] = name, ["arguments"] = arguments };
        foreach (var (key, value) in extra ?? []) parameters[key] = value?.DeepClone();
        return SendAsync("tools/call", parameters, request =>
        {
            if (arguments["claimId"] is JsonValue claimId) request.Headers.TryAddWithoutValidation("Mcp-Param-ClaimId", claimId.ToString());
        });
    }

    /// <summary>
    /// Sends a modern request.
    /// </summary>
    /// <param name="method">Method.</param>
    /// <param name="parameters">Params without <c>_meta</c> (added unless <paramref name="meta"/> overrides it).</param>
    /// <param name="adjust">Changes to the HTTP request after the standard headers are set.</param>
    /// <param name="meta">Replacement <c>_meta</c> (use to send malformed metadata).</param>
    /// <returns>The reply.</returns>
    public async Task<McpReply> SendAsync(string method, JsonObject parameters, Action<HttpRequestMessage>? adjust = null, JsonObject? meta = null)
    {
        var body = (JsonObject)parameters.DeepClone();
        body["_meta"] = meta ?? new JsonObject
        {
            ["io.modelcontextprotocol/protocolVersion"] = Version,
            ["io.modelcontextprotocol/clientInfo"] = new JsonObject { ["name"] = "stateless-test-agent", ["version"] = "1.0" },
            ["io.modelcontextprotocol/clientCapabilities"] = capabilities?.DeepClone() ?? new JsonObject(),
        };
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = Interlocked.Increment(ref _nextId), ["method"] = method, ["params"] = body };

        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        if (actorToken is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", actorToken);
        if (subjectToken is not null) request.Headers.TryAddWithoutValidation("X-Subject-Token", subjectToken);
        request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", Version);
        request.Headers.TryAddWithoutValidation("Mcp-Method", method);
        if ((parameters["name"] ?? parameters["uri"]) is JsonValue name) request.Headers.TryAddWithoutValidation("Mcp-Name", name.ToString());
        adjust?.Invoke(request);

        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return new McpReply(response.StatusCode, McpTestClient.Parse(text), response.Headers);
    }
}
