using System.Text.Json.Nodes;
using LlmGateway.Pipeline.Model;
using LlmGateway.Pipeline.Providers;
using LlmGateway.Pipeline.Routing;

namespace LlmGateway.Providers.Anthropic;

/// <summary>
/// The Anthropic Messages wire format: request bodies from the internal shape, and messages and stream events back.
/// </summary>
public static class AnthropicWire
{
    /// <summary>
    /// Builds a Messages request body.
    /// </summary>
    /// <param name="binding">Binding.</param>
    /// <param name="request">Request; its output limit is resolved (Messages requires one).</param>
    /// <param name="stream">Whether to stream.</param>
    /// <returns>The body.</returns>
    public static JsonObject Body(ProviderBinding binding, ChatRequest request, bool stream)
    {
        var system = string.Join("\n\n", request.Messages.Where(m => m.Role is ChatRoles.System or ChatRoles.Developer).Select(m => m.Text).OfType<string>());
        var body = new JsonObject
        {
            ["model"] = binding.UpstreamModel,
            ["max_tokens"] = request.MaxOutputTokens ?? binding.Limits.DefaultMaxOutputTokens,
            ["messages"] = new JsonArray([.. Messages(request.Messages)]),
        };
        if (system.Length > 0) body["system"] = system;
        if (request.Tools.Count > 0)
        {
            body["tools"] = new JsonArray([.. request.Tools.Select(t => (JsonNode)new JsonObject
            {
                ["name"] = t.Name,
                ["description"] = t.Description,
                ["input_schema"] = t.Parameters is { } p ? JsonNode.Parse(p.GetRawText()) : new JsonObject { ["type"] = "object" },
            })]);
        }

        if (request.Sampling.Temperature is { } temperature) body["temperature"] = temperature;
        if (request.Sampling.TopP is { } topP) body["top_p"] = topP;
        if (request.Sampling.Stop is { Count: > 0 } stop) body["stop_sequences"] = new JsonArray([.. stop.Select(s => (JsonNode?)JsonValue.Create(s))]);
        if (stream) body["stream"] = true;
        return body;
    }

    /// <summary>
    /// Parses a Messages response.
    /// </summary>
    /// <param name="body">Body.</param>
    /// <param name="binding">Binding, for messages.</param>
    /// <returns>The completion.</returns>
    /// <exception cref="UpstreamException">When the body has no content.</exception>
    public static ChatCompletion ParseMessage(JsonNode body, ProviderBinding binding)
    {
        if (body["content"] is not JsonArray content) throw new UpstreamException(UpstreamFailure.Refused, $"Binding {binding.Name} returned no content.");
        var text = string.Concat(content.Where(b => b?["type"]?.GetValue<string>() == "text").Select(b => b?["text"]?.GetValue<string>()));
        var calls = content.Where(b => b?["type"]?.GetValue<string>() == "tool_use")
            .Select(b => new ToolCall(b!["id"]?.GetValue<string>() ?? string.Empty, b["name"]?.GetValue<string>() ?? string.Empty, b["input"]?.ToJsonString() ?? "{}"))
            .ToList();
        var message = new ChatMessage(ChatRoles.Assistant, text.Length > 0 ? [ContentPart.OfText(text)] : [], calls.Count > 0 ? calls : null);
        return new ChatCompletion(body["model"]?.GetValue<string>() ?? binding.UpstreamModel, [new ChatChoice(0, message, Finish(body["stop_reason"]?.GetValue<string>()))], Usage(body["usage"]));
    }

    /// <summary>
    /// Maps a stop reason to the OpenAI finish reason the inbound surface reports.
    /// </summary>
    /// <param name="stopReason">Anthropic stop reason.</param>
    /// <returns>The finish reason.</returns>
    public static string? Finish(string? stopReason) => stopReason switch
    {
        "end_turn" or "stop_sequence" => "stop",
        "max_tokens" => "length",
        "tool_use" => "tool_calls",
        null => null,
        _ => stopReason,
    };

    /// <summary>
    /// Writes messages: system and developer turns are lifted to <c>system</c>; tool results become user turns of
    /// <c>tool_result</c> blocks; tool calls become <c>tool_use</c> blocks.
    /// </summary>
    private static IEnumerable<JsonNode> Messages(IReadOnlyList<ChatMessage> messages)
    {
        foreach (var message in messages.Where(m => m.Role is not (ChatRoles.System or ChatRoles.Developer)))
        {
            if (message.Role == ChatRoles.Tool)
            {
                yield return new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = message.ToolCallId, ["content"] = message.Text ?? string.Empty }),
                };
                continue;
            }

            var blocks = new JsonArray();
            foreach (var part in message.Content)
            {
                blocks.Add(part.Type == ContentTypes.Text
                    ? new JsonObject { ["type"] = "text", ["text"] = part.Text }
                    : part.Data is { } data ? JsonNode.Parse(data.GetRawText()) : null);
            }

            foreach (var call in message.ToolCalls ?? [])
            {
                blocks.Add(new JsonObject { ["type"] = "tool_use", ["id"] = call.Id, ["name"] = call.Name, ["input"] = JsonNode.Parse(string.IsNullOrWhiteSpace(call.Arguments) ? "{}" : call.Arguments) });
            }

            yield return new JsonObject { ["role"] = message.Role == ChatRoles.Assistant ? "assistant" : "user", ["content"] = blocks };
        }
    }

    /// <summary>
    /// Reads usage: input includes cache reads and writes; cache reads are the cached input.
    /// </summary>
    private static TokenUsage? Usage(JsonNode? usage)
    {
        if (usage is not JsonObject u) return null;
        var cached = Number(u["cache_read_input_tokens"]);
        return new TokenUsage(Number(u["input_tokens"]) + cached + Number(u["cache_creation_input_tokens"]), Number(u["output_tokens"]), cached);
    }

    /// <summary>
    /// Reads an optional integer.
    /// </summary>
    private static long Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<long>(out var number) ? number : 0;

    /// <summary>
    /// Folds Messages stream events (<c>message_start</c>, <c>content_block_*</c>, <c>message_delta</c>,
    /// <c>message_stop</c>) into the internal stream.
    /// </summary>
    public sealed class StreamState
    {
        private readonly Dictionary<int, int> _toolIndex = [];
        private TokenUsage? _usage;
        private string? _model;

        /// <summary>Whether the message ended.</summary>
        public bool Done { get; private set; }

        /// <summary>
        /// Parses one event.
        /// </summary>
        /// <param name="data">Event data.</param>
        /// <returns>Internal events.</returns>
        public IEnumerable<ChatStreamEvent> Parse(JsonNode? data)
        {
            switch (data?["type"]?.GetValue<string>())
            {
                case "message_start":
                    _model = data["message"]?["model"]?.GetValue<string>();
                    _usage = Usage(data["message"]?["usage"]);
                    break;
                case "content_block_start":
                    if (data["content_block"] is JsonObject block && block["type"]?.GetValue<string>() == "tool_use")
                    {
                        var index = _toolIndex[data["index"]!.GetValue<int>()] = _toolIndex.Count;
                        yield return new ChatStreamEvent(ToolCall: new ToolCallDelta(index, block["id"]?.GetValue<string>(), block["name"]?.GetValue<string>(), null), UpstreamModel: _model);
                    }

                    break;
                case "content_block_delta":
                    var delta = data["delta"];
                    if (delta?["type"]?.GetValue<string>() == "text_delta") yield return new ChatStreamEvent(Text: delta["text"]?.GetValue<string>(), UpstreamModel: _model);
                    if (delta?["type"]?.GetValue<string>() == "input_json_delta" && _toolIndex.TryGetValue(data["index"]!.GetValue<int>(), out var tool))
                    {
                        yield return new ChatStreamEvent(ToolCall: new ToolCallDelta(tool, null, null, delta["partial_json"]?.GetValue<string>()), UpstreamModel: _model);
                    }

                    break;
                case "message_delta":
                    if (data["delta"]?["stop_reason"]?.GetValue<string>() is { } stop) yield return new ChatStreamEvent(FinishReason: Finish(stop), UpstreamModel: _model);
                    if (data["usage"]?["output_tokens"] is { } output)
                    {
                        _usage = new TokenUsage(_usage?.InputTokens ?? 0, Number(output), _usage?.CachedInputTokens ?? 0);
                    }

                    break;
                case "message_stop":
                    Done = true;
                    if (_usage is not null) yield return new ChatStreamEvent(Usage: _usage, UpstreamModel: _model);
                    break;
                case "error":
                    throw new UpstreamException(UpstreamFailure.Unavailable, "The provider ended the stream with an error.");
            }
        }
    }
}
