using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agent.Sdk.Identity;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Agent.Sdk.Gateways;

/// <summary>
/// The outcome of one tool call, as the model will read it.
/// </summary>
/// <param name="Text">Result text (or the structured result as JSON).</param>
/// <param name="IsError">Whether the tool reported a failure.</param>
public sealed record ToolOutcome(string Text, bool IsError);

/// <summary>
/// The agent's only tool client (AR-F03): an MCP session through the MCP gateway with the agent's workload token and the
/// person's token unchanged, so every tool is governed by the access contract. There is no way to point it elsewhere.
/// </summary>
/// <param name="httpClients">HTTP client factory.</param>
/// <param name="options">Agent options.</param>
/// <param name="credential">The agent's credential.</param>
public sealed class McpGatewayClient(IHttpClientFactory httpClients, IOptions<AgentOptions> options, IAgentCredential credential)
{
    /// <summary>Gateway name on refusals and spans; also the named HTTP client.</summary>
    public const string GatewayName = "mcp-gateway";

    /// <summary>
    /// Opens a tool session for one turn.
    /// </summary>
    /// <param name="caller">The person.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The session.</returns>
    /// <exception cref="GatewayRefusal">When the gateway refuses the agent or the person.</exception>
    public async Task<ToolSession> OpenAsync(AgentCaller caller, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = settings.McpGateway.Endpoint!,
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string>
                {
                    ["Authorization"] = $"Bearer {await credential.GetTokenAsync(settings.McpGateway.Scope, cancellationToken)}",
                    [settings.SubjectTokenHeader] = caller.Token,
                },
            },
            httpClients.CreateClient(GatewayName),
            ownsHttpClient: true);
        var client = await ToolSession.Guard(() => McpClient.CreateAsync(transport, cancellationToken: cancellationToken));
        var tools = await ToolSession.Guard(async () => await client.ListToolsAsync(cancellationToken: cancellationToken));
        return new ToolSession(client, [.. tools.Select(t => new ToolDefinition(t.Name, t.Description, t.ProtocolTool.InputSchema))]);
    }
}

/// <summary>
/// One turn's MCP session through the gateway.
/// </summary>
/// <param name="client">The MCP client.</param>
/// <param name="tools">Tools the gateway listed for this agent and person.</param>
public sealed class ToolSession(McpClient client, IReadOnlyList<ToolDefinition> tools) : IAsyncDisposable
{
    /// <summary>Tools the gateway listed (already filtered by the access contract).</summary>
    public IReadOnlyList<ToolDefinition> Tools { get; } = tools;

    /// <summary>
    /// Calls a tool.
    /// </summary>
    /// <param name="call">The model's tool call.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outcome.</returns>
    /// <exception cref="GatewayRefusal">When the gateway or the server refuses the call.</exception>
    public async Task<ToolOutcome> CallAsync(ToolCall call, CancellationToken cancellationToken)
    {
        Dictionary<string, object?> arguments;
        try
        {
            arguments = JsonSerializer.Deserialize<Dictionary<string, object?>>(call.Arguments) ?? [];
        }
        catch (JsonException)
        {
            return new ToolOutcome("The arguments were not a JSON object.", IsError: true);
        }

        var result = await Guard(async () => await client.CallToolAsync(call.Name, arguments, cancellationToken: cancellationToken));
        var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));
        if (text.Length == 0 && result.StructuredContent is { } structured) text = structured.GetRawText();
        return new ToolOutcome(text, result.IsError == true);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => client.DisposeAsync();

    /// <summary>
    /// Runs an MCP operation and surfaces a gateway refusal however the transport wrapped it.
    /// </summary>
    internal static async Task<T> Guard<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation();
        }
        catch (Exception ex) when (Find(ex) is { } refusal && !ReferenceEquals(refusal, ex))
        {
            throw refusal;
        }
    }

    /// <summary>
    /// Finds a refusal in an exception chain.
    /// </summary>
    private static GatewayRefusal? Find(Exception? ex) => ex switch
    {
        null => null,
        GatewayRefusal refusal => refusal,
        AggregateException aggregate => aggregate.InnerExceptions.Select(Find).FirstOrDefault(r => r is not null),
        _ => Find(ex.InnerException),
    };
}

/// <summary>
/// Turns the MCP gateway's structured refusals (a JSON-RPC error with <c>data.reason</c> and <c>data.class</c>) into
/// <see cref="GatewayRefusal"/>, which the MCP client would otherwise reduce to a status code or a message.
/// </summary>
public sealed class McpRefusalHandler : DelegatingHandler
{
    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        if (response.Content.Headers.ContentType?.MediaType != "application/json") return response;

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        var error = Parse(bytes)?["error"];
        if (error?["data"]?["reason"]?.GetValue<string>() is { } reason)
        {
            var refusal = new GatewayRefusal(
                McpGatewayClient.GatewayName,
                reason,
                error["data"]!["class"]?.GetValue<string>() ?? GatewayRefusal.ClassOf((int)response.StatusCode),
                error["message"]?.GetValue<string>() ?? "The MCP gateway refused the call.",
                response.Headers.RetryAfter?.Delta);
            response.Dispose();
            throw refusal;
        }

        var replaced = new ByteArrayContent(bytes);
        foreach (var header in response.Content.Headers) replaced.Headers.TryAddWithoutValidation(header.Key, header.Value);
        response.Content = replaced;
        return response;
    }

    /// <summary>
    /// Parses a JSON body, or returns <c>null</c>.
    /// </summary>
    private static JsonNode? Parse(byte[] bytes)
    {
        try
        {
            return JsonNode.Parse(Encoding.UTF8.GetString(bytes));
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
