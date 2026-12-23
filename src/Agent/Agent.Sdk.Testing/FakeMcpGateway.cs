using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace Agent.Sdk.Testing;

/// <summary>
/// The MCP gateway as an agent sees it: a real MCP server (official SDK, streamable HTTP) with scripted tools, which
/// refuses like the gateway does (HTTP status and a JSON-RPC error with <c>data.reason</c> and <c>data.class</c>) and
/// records the credentials every request carried.
/// </summary>
public sealed class FakeMcpGateway : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, Func<JsonElement, (string Text, bool IsError)>> _tools = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (HttpStatusCode Status, string Reason, string Class)> _refusals = new(StringComparer.Ordinal);
    private readonly WebApplication _app;

    /// <summary>
    /// Starts the gateway.
    /// </summary>
    public FakeMcpGateway()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddMcpServer().WithHttpTransport(http => http.Stateless = true)
            .WithListToolsHandler((_, _) => ValueTask.FromResult(new ListToolsResult
            {
                Tools = [.. _tools.Keys.Order(StringComparer.Ordinal).Select(name => new Tool
                {
                    Name = name,
                    Description = $"Test tool {name}.",
                    InputSchema = JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone(),
                })],
            }))
            .WithCallToolHandler((request, _) =>
            {
                var name = request.Params!.Name;
                Calls.Enqueue((name, JsonSerializer.Serialize(request.Params.Arguments)));
                var (text, isError) = _tools.TryGetValue(name, out var tool)
                    ? tool(JsonSerializer.SerializeToElement(request.Params.Arguments ?? new Dictionary<string, JsonElement>()))
                    : ($"Unknown tool {name}.", true);
                return ValueTask.FromResult(new CallToolResult { Content = [new TextContentBlock { Text = text }], IsError = isError });
            });
        _app = builder.Build();
        _app.Use(async (http, next) =>
        {
            Headers.Enqueue((http.Request.Headers.Authorization.ToString(), http.Request.Headers["X-Subject-Token"].ToString()));
            if (await RefusalAsync(http)) return;
            await next(http);
        });
        _app.MapMcp("/mcp");
        _app.StartAsync().GetAwaiter().GetResult();
    }

    /// <summary>The endpoint to configure as <c>Agent:McpGateway:Endpoint</c>.</summary>
    public static Uri Endpoint { get; } = new("https://mcp-gateway.test/mcp");

    /// <summary>Credential headers seen on each request (Authorization, X-Subject-Token).</summary>
    public ConcurrentQueue<(string Authorization, string SubjectToken)> Headers { get; } = new();

    /// <summary>Tool calls received (name and arguments).</summary>
    public ConcurrentQueue<(string Tool, string Arguments)> Calls { get; } = new();

    /// <summary>When set, every request is refused with this reason (e.g. <c>agent_suspended</c>).</summary>
    public (HttpStatusCode Status, string Reason, string Class)? RefuseAll { get; set; }

    /// <summary>
    /// The handler to use as the agent's MCP gateway HTTP client.
    /// </summary>
    /// <returns>The handler.</returns>
    public HttpMessageHandler CreateHandler() => _app.GetTestServer().CreateHandler();

    /// <summary>
    /// Adds a tool.
    /// </summary>
    /// <param name="name">Tool name.</param>
    /// <param name="handler">Returns the result text and whether it is an error.</param>
    /// <returns>This gateway.</returns>
    public FakeMcpGateway Tool(string name, Func<JsonElement, (string Text, bool IsError)> handler)
    {
        _tools[name] = handler;
        return this;
    }

    /// <summary>
    /// Refuses calls to one tool as the gateway would.
    /// </summary>
    /// <param name="name">Tool name.</param>
    /// <param name="status">HTTP status.</param>
    /// <param name="reason">Reason.</param>
    /// <param name="errorClass">Class.</param>
    /// <returns>This gateway.</returns>
    public FakeMcpGateway Refuse(string name, HttpStatusCode status, string reason, string errorClass)
    {
        _refusals[name] = (status, reason, errorClass);
        return this;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    /// <summary>
    /// Writes a gateway refusal when one applies.
    /// </summary>
    private async Task<bool> RefusalAsync(HttpContext http)
    {
        if (!HttpMethods.IsPost(http.Request.Method)) return false;
        http.Request.EnableBuffering();
        var body = await new StreamReader(http.Request.Body, Encoding.UTF8, leaveOpen: true).ReadToEndAsync();
        http.Request.Body.Position = 0;
        var message = JsonNode.Parse(body);
        var refusal = RefuseAll ?? (message?["method"]?.GetValue<string>() == "tools/call" && message["params"]?["name"]?.GetValue<string>() is { } tool && _refusals.TryGetValue(tool, out var found) ? found : null);
        if (refusal is not { } r) return false;

        http.Response.StatusCode = (int)r.Status;
        http.Response.ContentType = "application/json";
        await http.Response.WriteAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = message?["id"]?.DeepClone(),
            ["error"] = new JsonObject { ["code"] = -31003, ["message"] = $"Refused: {r.Reason}.", ["data"] = new JsonObject { ["reason"] = r.Reason, ["class"] = r.Class } },
        }.ToJsonString());
        return true;
    }
}
