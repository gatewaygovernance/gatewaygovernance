using System.Text.Json;
using System.Text.Json.Nodes;
using LlmGateway.Pipeline.Model;
using LlmGateway.Pipeline.Providers;
using LlmGateway.Pipeline.Routing;

namespace LlmGateway.Providers.OpenAi;

/// <summary>
/// The OpenAI Chat Completions wire format, upstream side: builds request bodies from the internal shape and parses
/// completions and stream chunks back into it.
/// </summary>
public static class OpenAiWire
{
    /// <summary>
    /// Builds a chat request body for the binding's upstream model.
    /// </summary>
    /// <param name="binding">Binding.</param>
    /// <param name="request">Request.</param>
    /// <param name="stream">Whether to stream.</param>
    /// <returns>The body.</returns>
    public static JsonObject ChatBody(ProviderBinding binding, ChatRequest request, bool stream)
    {
        var body = new JsonObject
        {
            ["model"] = binding.UpstreamModel,
            ["messages"] = new JsonArray([.. request.Messages.Select(Message)]),
        };
        if (request.MaxOutputTokens is { } max) body["max_tokens"] = max;
        if (request.Tools.Count > 0) body["tools"] = new JsonArray([.. request.Tools.Select(Tool)]);
        if (request.ToolChoice is { } choice) body["tool_choice"] = JsonNode.Parse(choice.GetRawText());
        if (request.ResponseFormat is { } format) body["response_format"] = JsonNode.Parse(format.GetRawText());

        var sampling = request.Sampling;
        if (sampling.Temperature is { } temperature) body["temperature"] = temperature;
        if (sampling.TopP is { } topP) body["top_p"] = topP;
        if (sampling.Stop is { Count: > 0 } stop) body["stop"] = new JsonArray([.. stop.Select(s => (JsonNode?)JsonValue.Create(s))]);
        if (sampling.Seed is { } seed) body["seed"] = seed;
        if (sampling.PresencePenalty is { } presence) body["presence_penalty"] = presence;
        if (sampling.FrequencyPenalty is { } frequency) body["frequency_penalty"] = frequency;
        if (stream)
        {
            body["stream"] = true;
            body["stream_options"] = new JsonObject { ["include_usage"] = true };
        }

        return body;
    }

    /// <summary>
    /// Parses a completion.
    /// </summary>
    /// <param name="body">Response body.</param>
    /// <param name="binding">Binding, for messages.</param>
    /// <returns>The completion.</returns>
    /// <exception cref="UpstreamException">When the body has no choices.</exception>
    public static ChatCompletion ParseCompletion(JsonNode body, ProviderBinding binding)
    {
        if (body["choices"] is not JsonArray { Count: > 0 } choices) throw new UpstreamException(UpstreamFailure.Refused, $"Binding {binding.Name} returned no choices.");
        var parsed = choices.Select((c, i) => new ChatChoice(
            c?["index"]?.GetValue<int>() ?? i,
            new ChatMessage(
                ChatRoles.Assistant,
                c?["message"]?["content"]?.GetValue<string>() is { } text ? [ContentPart.OfText(text)] : [],
                ToolCalls(c?["message"]?["tool_calls"] as JsonArray)),
            c?["finish_reason"]?.GetValue<string>())).ToList();
        return new ChatCompletion(body["model"]?.GetValue<string>() ?? binding.UpstreamModel, parsed, Usage(body["usage"]));
    }

    /// <summary>
    /// Parses one stream chunk into events.
    /// </summary>
    /// <param name="chunk">Chunk.</param>
    /// <returns>Events.</returns>
    public static IEnumerable<ChatStreamEvent> ParseChunk(JsonNode? chunk)
    {
        if (chunk is null) yield break;
        var model = chunk["model"]?.GetValue<string>();
        foreach (var choice in (chunk["choices"] as JsonArray ?? []).Where(c => (c?["index"]?.GetValue<int>() ?? 0) == 0))
        {
            var delta = choice?["delta"];
            if (delta?["content"]?.GetValue<string>() is { Length: > 0 } text) yield return new ChatStreamEvent(Text: text, UpstreamModel: model);
            foreach (var call in delta?["tool_calls"] as JsonArray ?? [])
            {
                yield return new ChatStreamEvent(
                    ToolCall: new ToolCallDelta(
                        call?["index"]?.GetValue<int>() ?? 0,
                        call?["id"]?.GetValue<string>(),
                        call?["function"]?["name"]?.GetValue<string>(),
                        call?["function"]?["arguments"]?.GetValue<string>()),
                    UpstreamModel: model);
            }

            if (choice?["finish_reason"]?.GetValue<string>() is { } finish) yield return new ChatStreamEvent(FinishReason: finish, UpstreamModel: model);
        }

        if (Usage(chunk["usage"]) is { } usage) yield return new ChatStreamEvent(Usage: usage, UpstreamModel: model);
    }

    /// <summary>
    /// Writes a message in the wire shape.
    /// </summary>
    private static JsonNode Message(ChatMessage message)
    {
        var node = new JsonObject { ["role"] = message.Role };
        if (message.Content.All(p => p.Type == ContentTypes.Text))
        {
            node["content"] = message.Content.Count == 0 && message.ToolCalls is { Count: > 0 } ? null : message.Text ?? string.Empty;
        }
        else
        {
            node["content"] = new JsonArray([.. message.Content.Select(Part)]);
        }

        if (message.ToolCalls is { Count: > 0 } calls)
        {
            node["tool_calls"] = new JsonArray([.. calls.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.Id,
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Arguments },
            })]);
        }

        if (message.ToolCallId is { } id) node["tool_call_id"] = id;
        if (message.Name is { } name) node["name"] = name;
        return node;
    }

    /// <summary>
    /// Writes a content part: text by the gateway's (possibly redacted) text, anything else as received.
    /// </summary>
    private static JsonNode? Part(ContentPart part) =>
        part.Type == ContentTypes.Text
            ? new JsonObject { ["type"] = "text", ["text"] = part.Text }
            : part.Data is { } data ? JsonNode.Parse(data.GetRawText()) : null;

    /// <summary>
    /// Writes a tool definition.
    /// </summary>
    private static JsonNode Tool(ToolDefinition tool)
    {
        var function = new JsonObject { ["name"] = tool.Name };
        if (tool.Description is { } description) function["description"] = description;
        if (tool.Parameters is { } parameters) function["parameters"] = JsonNode.Parse(parameters.GetRawText());
        return new JsonObject { ["type"] = "function", ["function"] = function };
    }

    /// <summary>
    /// Reads tool calls.
    /// </summary>
    private static IReadOnlyList<ToolCall>? ToolCalls(JsonArray? calls) =>
        calls is null or { Count: 0 }
            ? null
            : calls.Select(c => new ToolCall(
                c?["id"]?.GetValue<string>() ?? string.Empty,
                c?["function"]?["name"]?.GetValue<string>() ?? string.Empty,
                c?["function"]?["arguments"]?.GetValue<string>() ?? "{}")).ToList();

    /// <summary>
    /// Reads usage, including cached input when reported.
    /// </summary>
    private static TokenUsage? Usage(JsonNode? usage) =>
        usage is JsonObject u
            ? new TokenUsage(
                Number(u["prompt_tokens"]),
                Number(u["completion_tokens"]),
                Number(u["prompt_tokens_details"]?["cached_tokens"]))
            : null;

    /// <summary>
    /// Reads an optional integer.
    /// </summary>
    private static long Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<long>(out var number) ? number : 0;
}
