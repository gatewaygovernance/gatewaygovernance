using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Agent.Sdk.Testing;

/// <summary>
/// The LLM gateway as an agent sees it: OpenAI-compatible chat completions, whole or streamed, and the gateway's
/// structured refusals. Script replies in order; with none left, it answers <see cref="DefaultAnswer"/>. Every request
/// is recorded with its headers, so tests can check the tokens and prompt version the agent sent.
/// </summary>
public sealed class FakeLlmGateway : HttpMessageHandler
{
    private readonly ConcurrentQueue<Func<JsonNode, bool, HttpResponseMessage>> _script = new();

    /// <summary>Requests received: headers and body.</summary>
    public ConcurrentQueue<(IReadOnlyDictionary<string, string> Headers, JsonNode Body)> Requests { get; } = new();

    /// <summary>Answer used when the script is empty.</summary>
    public string DefaultAnswer { get; set; } = "Done.";

    /// <summary>
    /// A stand-in model: when the script is empty, it is called with the request so it can script the reply (for
    /// evaluation suites that need answers that depend on the conversation).
    /// </summary>
    public Action<JsonNode, FakeLlmGateway>? Model { get; set; }

    /// <summary>Tokens reported per call.</summary>
    public long TokensPerCall { get; set; } = 100;

    /// <summary>
    /// Scripts a text answer (streamed as one chunk per word when the agent streams).
    /// </summary>
    /// <param name="text">Answer.</param>
    /// <returns>This gateway.</returns>
    public FakeLlmGateway Answer(string text)
    {
        _script.Enqueue((_, stream) => stream ? Stream(text.Split(' ').Select((w, i) => i == 0 ? w : " " + w), null) : Whole(new JsonObject { ["role"] = "assistant", ["content"] = text }, "stop"));
        return this;
    }

    /// <summary>
    /// Scripts a tool call.
    /// </summary>
    /// <param name="tool">Tool name.</param>
    /// <param name="arguments">Arguments (JSON).</param>
    /// <returns>This gateway.</returns>
    public FakeLlmGateway CallTool(string tool, string arguments = "{}")
    {
        _script.Enqueue((_, stream) =>
        {
            var id = $"call-{Guid.NewGuid():N}";
            return stream
                ? Stream([], new JsonArray(new JsonObject { ["index"] = 0, ["id"] = id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = tool, ["arguments"] = arguments } }))
                : Whole(new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = null,
                    ["tool_calls"] = new JsonArray(new JsonObject { ["id"] = id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = tool, ["arguments"] = arguments } }),
                }, "tool_calls");
        });
        return this;
    }

    /// <summary>
    /// Scripts a refusal before any output.
    /// </summary>
    /// <param name="status">HTTP status.</param>
    /// <param name="code">Gateway reason.</param>
    /// <param name="errorClass">Error-contract class.</param>
    /// <param name="retryAfter">Retry-After seconds, for rate limits.</param>
    /// <returns>This gateway.</returns>
    public FakeLlmGateway Refuse(HttpStatusCode status, string code, string errorClass, int? retryAfter = null)
    {
        _script.Enqueue((_, _) =>
        {
            var response = new HttpResponseMessage(status) { Content = Json(Error(code, errorClass)) };
            if (retryAfter is { } seconds) response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
            return response;
        });
        return this;
    }

    /// <summary>
    /// Scripts a stream the gateway ends with a refusal after releasing some text (e.g. content safety).
    /// </summary>
    /// <param name="released">Text released before the refusal.</param>
    /// <param name="code">Gateway reason.</param>
    /// <param name="errorClass">Error-contract class.</param>
    /// <returns>This gateway.</returns>
    public FakeLlmGateway StreamThenRefuse(string released, string code, string errorClass)
    {
        _script.Enqueue((_, _) =>
        {
            var body = new StringBuilder();
            body.Append("data: ").Append(Chunk(new JsonObject { ["content"] = released }, null).ToJsonString()).Append("\n\n");
            body.Append("data: ").Append(Error(code, errorClass).ToJsonString()).Append("\n\ndata: [DONE]\n\n");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.ToString(), Encoding.UTF8, "text/event-stream") };
        });
        return this;
    }

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
        Requests.Enqueue((request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase), body));
        var stream = body["stream"]?.GetValue<bool>() == true;
        if (_script.IsEmpty) Model?.Invoke(body, this);
        return _script.TryDequeue(out var next)
            ? next(body, stream)
            : stream ? Stream([DefaultAnswer], null) : Whole(new JsonObject { ["role"] = "assistant", ["content"] = DefaultAnswer }, "stop");
    }

    /// <summary>
    /// A whole completion.
    /// </summary>
    private HttpResponseMessage Whole(JsonObject message, string finish) => new(HttpStatusCode.OK)
    {
        Content = Json(new JsonObject
        {
            ["id"] = "chatcmpl-test",
            ["object"] = "chat.completion",
            ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["message"] = message, ["finish_reason"] = finish }),
            ["usage"] = Usage(),
        }),
    };

    /// <summary>
    /// A streamed completion.
    /// </summary>
    private HttpResponseMessage Stream(IEnumerable<string> pieces, JsonArray? toolCalls)
    {
        var body = new StringBuilder();
        foreach (var piece in pieces) body.Append("data: ").Append(Chunk(new JsonObject { ["content"] = piece }, null).ToJsonString()).Append("\n\n");
        if (toolCalls is not null) body.Append("data: ").Append(Chunk(new JsonObject { ["tool_calls"] = toolCalls }, null).ToJsonString()).Append("\n\n");
        body.Append("data: ").Append(Chunk(new JsonObject(), toolCalls is null ? "stop" : "tool_calls").ToJsonString()).Append("\n\n");
        body.Append("data: ").Append(new JsonObject { ["choices"] = new JsonArray(), ["usage"] = Usage() }.ToJsonString()).Append("\n\ndata: [DONE]\n\n");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.ToString(), Encoding.UTF8, "text/event-stream") };
    }

    /// <summary>
    /// One stream chunk.
    /// </summary>
    private static JsonObject Chunk(JsonObject delta, string? finish) => new()
    {
        ["object"] = "chat.completion.chunk",
        ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finish }),
    };

    /// <summary>
    /// The usage object.
    /// </summary>
    private JsonObject Usage() => new() { ["prompt_tokens"] = TokensPerCall / 2, ["completion_tokens"] = TokensPerCall / 2, ["total_tokens"] = TokensPerCall };

    /// <summary>
    /// The gateway's error body.
    /// </summary>
    private static JsonObject Error(string code, string errorClass) => new()
    {
        ["error"] = new JsonObject { ["type"] = "invalid_request_error", ["code"] = code, ["message"] = $"Refused: {code}.", ["param"] = null, ["class"] = errorClass },
    };

    /// <summary>
    /// JSON content.
    /// </summary>
    private static StringContent Json(JsonNode node) => new(node.ToJsonString(), Encoding.UTF8, "application/json");
}
