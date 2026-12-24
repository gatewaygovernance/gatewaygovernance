using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Gateway.TestSupport;

/// <summary>
/// A minimal in-process MCP backend that answers instantly (no network, no work), so load tests measure only the
/// gateway's own overhead (the latency budget excludes backend time). It advertises the <see cref="TestCatalog"/> tools so pinned
/// manifests verify, and speaks both protocol eras (it answers <c>server/discover</c>, so the gateway calls it
/// statelessly).
/// </summary>
/// <param name="resultText">Text every tool call returns.</param>
public sealed class InstantBackendHandler(string resultText = "Claim C1: status paid") : HttpMessageHandler
{
    private static readonly string ToolList = new JsonObject
    {
        ["tools"] = new JsonArray(TestCatalog.All.Select(t => (JsonNode?)new JsonObject
        {
            ["name"] = t.Name,
            ["description"] = t.Description,
            ["inputSchema"] = JsonNode.Parse(t.InputSchema),
            ["outputSchema"] = t.OutputSchema is null ? null : JsonNode.Parse(t.OutputSchema),
        }).ToArray()),
    }.ToJsonString();

    private readonly string _result = new JsonObject
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = resultText }),
        ["isError"] = false,
    }.ToJsonString();

    private static readonly string Discover = new JsonObject
    {
        ["resultType"] = "complete",
        ["supportedVersions"] = new JsonArray("2026-07-28", "2025-11-25"),
        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
        ["ttlMs"] = 0,
        ["cacheScope"] = "public",
    }.ToJsonString();

    /// <summary>
    /// Answers server/discover, initialize, notifications, tools/list and tools/call.
    /// </summary>
    /// <param name="request">Request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The response.</returns>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var message = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
        var id = message["id"]?.ToJsonString();
        if (id is null) return new HttpResponseMessage(HttpStatusCode.Accepted);

        var result = message["method"]?.ToString() switch
        {
            "initialize" => new JsonObject
            {
                ["protocolVersion"] = message["params"]?["protocolVersion"]?.ToString(),
                ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                ["serverInfo"] = new JsonObject { ["name"] = "instant", ["version"] = "1" },
            }.ToJsonString(),
            "server/discover" => Discover,
            "tools/list" => ToolList,
            _ => _result,
        };
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":" + result + "}", Encoding.UTF8, "application/json"),
        };
        response.Headers.TryAddWithoutValidation("Mcp-Session-Id", "instant-session");
        return response;
    }
}
