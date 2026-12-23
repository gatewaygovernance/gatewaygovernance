using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;
using Platform.Messaging;

namespace Gateway.IntegrationTests;

/// <summary>
/// <c>subscriptions/listen</c> (MCP 2026-07-28): acknowledged notification types, tool-list changes pushed when the
/// registry changes the agent's contract, graceful completion when the stream must end, and the per-agent stream cap.
/// </summary>
public sealed class SubscriptionTests : GatewayTestBase
{
    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["Gateway:MaxSubscriptionDuration"] = "00:00:03",
        ["Gateway:SubscriptionKeepAlive"] = "00:00:01",
        ["Gateway:MaxSubscriptionsPerAgent"] = "1",
    };

    /// <summary>
    /// Resource update subscriptions are not acknowledged; a contract change for the agent is pushed with the
    /// subscription id.
    /// </summary>
    [Fact]
    public async Task ContractChange_IsPushed()
    {
        var agentId = Guid.NewGuid();
        Gateway.Policies.Set(TestPolicies.ClaimsAgent("spn-listen", agentId: agentId));
        using var stream = await OpenAsync("spn-listen", new JsonObject { ["toolsListChanged"] = true, ["promptsListChanged"] = true, ["resourceSubscriptions"] = new JsonArray("claims://claims/C1") });

        var ack = await stream.NextMessageAsync();
        await using var probe = new EventProbe(Gateway.Services, IntegrationTopics.ContractChanged);
        await probe.Transport.PublishAsync(
            new IntegrationEvent(Guid.NewGuid(), IntegrationTopics.ContractChanged, "ContractChanged", DateTimeOffset.UtcNow, $$"""{"agentId":"{{agentId}}"}"""),
            CancellationToken.None);
        var changed = await stream.NextMessageAsync();
        var promptsChanged = await stream.NextMessageAsync();

        Assert.Equal("notifications/subscriptions/acknowledged", ack["method"]!.GetValue<string>());
        Assert.Equal(new JsonObject { ["toolsListChanged"] = true, ["promptsListChanged"] = true }.ToJsonString(), ack["params"]!["notifications"]!.ToJsonString());
        Assert.Equal(7, ack["params"]!["_meta"]!["io.modelcontextprotocol/subscriptionId"]!.GetValue<int>());
        Assert.Equal("notifications/tools/list_changed", changed["method"]!.GetValue<string>());
        Assert.Equal(7, changed["params"]!["_meta"]!["io.modelcontextprotocol/subscriptionId"]!.GetValue<int>());
        Assert.Equal("notifications/prompts/list_changed", promptsChanged["method"]!.GetValue<string>());
    }

    /// <summary>A stream ends gracefully (completion result carrying the subscription id) when its time is up.</summary>
    [Fact]
    public async Task Stream_EndsGracefully()
    {
        using var stream = await OpenAsync(AgentPrincipal, new JsonObject { ["toolsListChanged"] = true });

        await stream.NextMessageAsync();
        var completion = await stream.NextMessageAsync();

        Assert.Equal(7, completion["id"]!.GetValue<int>());
        Assert.Equal("complete", completion["result"]!["resultType"]!.GetValue<string>());
        Assert.Equal(7, completion["result"]!["_meta"]!["io.modelcontextprotocol/subscriptionId"]!.GetValue<int>());
    }

    /// <summary>Streams are capped per agent; a legacy session cannot open one.</summary>
    [Fact]
    public async Task Streams_AreCapped_AndModernOnly()
    {
        using var first = await OpenAsync(AgentPrincipal, new JsonObject { ["toolsListChanged"] = true });
        await first.NextMessageAsync();

        var second = await Gateway.ModernAgent(AgentPrincipal).SendAsync("subscriptions/listen", new JsonObject { ["notifications"] = new JsonObject() });
        var legacy = await (await InitializedAgentAsync()).SendAsync("subscriptions/listen", new JsonObject());

        Assert.Equal((HttpStatusCode.TooManyRequests, "subscription_limit"), (second.Status, second.Reason));
        Assert.Equal(-32601, legacy.Body!["error"]!["code"]!.GetValue<int>());
    }

    /// <summary>
    /// Opens a subscription stream (request id 7) and returns a reader over its SSE messages.
    /// </summary>
    private async Task<SseStream> OpenAsync(string principal, JsonObject notifications)
    {
        var body = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 7,
            ["method"] = "subscriptions/listen",
            ["params"] = new JsonObject
            {
                ["notifications"] = notifications,
                ["_meta"] = new JsonObject
                {
                    ["io.modelcontextprotocol/protocolVersion"] = StatelessMcpClient.Version,
                    ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject(),
                },
            },
        };
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Gateway.AgentIssuer.Token(principal));
        request.Headers.TryAddWithoutValidation("X-Subject-Token", Gateway.SubjectToken());
        request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", StatelessMcpClient.Version);
        request.Headers.TryAddWithoutValidation("Mcp-Method", "subscriptions/listen");

        var response = await Gateway.CreateClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        return new SseStream(response, new StreamReader(await response.Content.ReadAsStreamAsync()));
    }

    /// <summary>
    /// Reads SSE <c>data:</c> messages, skipping keep-alive comments.
    /// </summary>
    /// <param name="Response">HTTP response (disposed with the reader).</param>
    /// <param name="Reader">Body reader.</param>
    private sealed record SseStream(HttpResponseMessage Response, StreamReader Reader) : IDisposable
    {
        /// <summary>
        /// Returns the next JSON-RPC message on the stream (10 s timeout).
        /// </summary>
        public async Task<JsonObject> NextMessageAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (await Reader.ReadLineAsync(timeout.Token) is { } line)
            {
                if (line.StartsWith("data:", StringComparison.Ordinal)) return JsonNode.Parse(line["data:".Length..])!.AsObject();
            }

            throw new EndOfStreamException("The stream ended.");
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Reader.Dispose();
            Response.Dispose();
        }
    }
}
