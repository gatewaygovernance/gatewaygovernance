using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Gateway.TestSupport;

namespace LlmGateway.IntegrationTests.Infrastructure;

/// <summary>
/// Stub OpenAI-compatible providers at <see cref="LlmGatewayFactory.PrimaryEndpoint"/> and
/// <see cref="LlmGatewayFactory.SecondaryEndpoint"/>. Each answers chat with a scripted reply (or a scripted status)
/// and records what it received, so tests can check what reached the provider.
/// </summary>
public sealed class FakeModelServer
{
    /// <summary>
    /// Creates the providers.
    /// </summary>
    public FakeModelServer()
    {
        foreach (var endpoint in new[] { LlmGatewayFactory.PrimaryEndpoint, LlmGatewayFactory.SecondaryEndpoint })
        {
            Handler.Handle($"{endpoint}/chat/completions", request => ChatAsync(endpoint, request));
            Handler.Handle($"{endpoint}/embeddings", request => EmbeddingsAsync(endpoint, request));
        }
    }

    /// <summary>HTTP handler serving both providers.</summary>
    public StubHttpHandler Handler { get; } = new();

    /// <summary>Requests received, with the endpoint that received them.</summary>
    public ConcurrentQueue<(string Endpoint, HttpRequestMessage Request, JsonNode Body)> Received { get; } = new();

    /// <summary>Status each endpoint answers with instead of a reply (e.g. 503 to force failover).</summary>
    public ConcurrentDictionary<string, HttpStatusCode> Failing { get; } = new(StringComparer.Ordinal);

    /// <summary>Text the model answers with.</summary>
    public string Reply { get; set; } = "The claim was paid.";

    /// <summary>How long a chat answer takes.</summary>
    public TimeSpan Delay { get; set; }

    /// <summary>Characters per streamed delta.</summary>
    public int ChunkSize { get; set; } = 5;

    /// <summary>Usage the model reports.</summary>
    public (int Input, int Output, int Cached) Usage { get; set; } = (12, 7, 0);

    /// <summary>Whether answers omit usage.</summary>
    public bool OmitUsage { get; set; }

    /// <summary>Endpoints that accept a chat request and then never send the body, until the caller gives up.</summary>
    public ConcurrentDictionary<string, bool> Stalled { get; } = new(StringComparer.Ordinal);

    /// <summary>Arguments of a <c>lookup</c> tool call the model asks for after its text, or <c>null</c> for none.</summary>
    public string? ToolCallArguments { get; set; }

    /// <summary>
    /// Answers a chat request.
    /// </summary>
    private async Task<HttpResponseMessage> ChatAsync(string endpoint, HttpRequestMessage request)
    {
        var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync())!;
        Received.Enqueue((endpoint, request, body));
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay);
        if (Failing.TryGetValue(endpoint, out var status)) return new HttpResponseMessage(status) { Content = new StringContent("{\"error\":{\"message\":\"echo: secret prompt\"}}") };
        if (Stalled.ContainsKey(endpoint)) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StalledContent() };
        if (body["stream"]?.GetValue<bool>() == true) return Stream(body["model"]?.GetValue<string>());

        var message = new JsonObject { ["role"] = "assistant", ["content"] = Reply };
        if (ToolCallArguments is { } arguments)
        {
            message["tool_calls"] = new JsonArray(new JsonObject
            {
                ["id"] = "call-1",
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = "lookup", ["arguments"] = arguments },
            });
        }

        var reply = new JsonObject
        {
            ["id"] = "upstream-1",
            ["object"] = "chat.completion",
            ["model"] = body["model"]?.GetValue<string>(),
            ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["message"] = message, ["finish_reason"] = "stop" }),
        };
        if (!OmitUsage)
        {
            reply["usage"] = new JsonObject
            {
                ["prompt_tokens"] = Usage.Input,
                ["completion_tokens"] = Usage.Output,
                ["total_tokens"] = Usage.Input + Usage.Output,
                ["prompt_tokens_details"] = new JsonObject { ["cached_tokens"] = Usage.Cached },
            };
        }

        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply.ToJsonString(), Encoding.UTF8, "application/json") };
    }

    /// <summary>
    /// Streams <see cref="Reply"/> in <see cref="ChunkSize"/>-character deltas, then the finish reason and usage.
    /// </summary>
    private HttpResponseMessage Stream(string? model)
    {
        var events = new StringBuilder();
        for (var i = 0; i < Reply.Length; i += ChunkSize)
        {
            var delta = new JsonObject { ["content"] = Reply.Substring(i, Math.Min(ChunkSize, Reply.Length - i)) };
            events.Append("data: ").Append(new JsonObject { ["model"] = model, ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta }) }.ToJsonString()).Append("\n\n");
        }

        for (var i = 0; ToolCallArguments is { } arguments && i < arguments.Length; i += ChunkSize)
        {
            var function = new JsonObject { ["arguments"] = arguments.Substring(i, Math.Min(ChunkSize, arguments.Length - i)) };
            var call = new JsonObject { ["index"] = 0, ["function"] = function };
            if (i == 0)
            {
                call["id"] = "call-1";
                function["name"] = "lookup";
            }

            var delta = new JsonObject { ["tool_calls"] = new JsonArray(call) };
            events.Append("data: ").Append(new JsonObject { ["model"] = model, ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta }) }.ToJsonString()).Append("\n\n");
        }

        events.Append("data: ").Append(new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = new JsonObject(), ["finish_reason"] = "stop" }) }.ToJsonString()).Append("\n\n");
        events.Append("data: ").Append(new JsonObject
        {
            ["choices"] = new JsonArray(),
            ["usage"] = new JsonObject { ["prompt_tokens"] = Usage.Input, ["completion_tokens"] = Usage.Output },
        }.ToJsonString()).Append("\n\n");
        events.Append("data: [DONE]\n\n");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(events.ToString(), Encoding.UTF8, "text/event-stream") };
    }

    /// <summary>
    /// A body that never arrives: reading it waits until the reader cancels.
    /// </summary>
    private sealed class StalledContent : HttpContent
    {
        /// <inheritdoc />
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        /// <inheritdoc />
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken);

        /// <inheritdoc />
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    /// <summary>
    /// Answers an embeddings request with one three-dimensional vector per input.
    /// </summary>
    private async Task<HttpResponseMessage> EmbeddingsAsync(string endpoint, HttpRequestMessage request)
    {
        var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync())!;
        Received.Enqueue((endpoint, request, body));
        var inputs = body["input"]!.AsArray();
        var reply = new JsonObject
        {
            ["object"] = "list",
            ["model"] = body["model"]?.GetValue<string>(),
            ["data"] = new JsonArray([.. inputs.Select((_, i) => (JsonNode)new JsonObject { ["index"] = i, ["embedding"] = new JsonArray(0.1, 0.2, 0.3) })]),
            ["usage"] = new JsonObject { ["prompt_tokens"] = inputs.Count * 3, ["total_tokens"] = inputs.Count * 3 },
        };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply.ToJsonString(), Encoding.UTF8, "application/json") };
    }
}
