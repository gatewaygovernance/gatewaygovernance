using System.Text.Json;
using LlmGateway.Pipeline;
using LlmGateway.Pipeline.Errors;
using LlmGateway.Pipeline.Model;

namespace LlmGateway.Host.Surfaces;

/// <summary>
/// The OpenAI-compatible inbound surface (ADR-0017 decision 3): parses Chat Completions and Embeddings requests into
/// the internal shape. Only known fields are accepted, so a field the guardrail and the stages do not understand
/// cannot slip through to the provider. Provider-hosted tools and provider-side state are collected for provider-hosted-features.
/// </summary>
public sealed class OpenAiSurface : IInboundSurface
{
    /// <summary>Chat fields the gateway understands and forwards or acts on.</summary>
    private static readonly HashSet<string> ChatFields = new(StringComparer.Ordinal)
    {
        "model", "messages", "temperature", "top_p", "n", "stream", "stream_options", "stop", "max_tokens",
        "max_completion_tokens", "presence_penalty", "frequency_penalty", "seed", "tools", "tool_choice",
        "parallel_tool_calls", "response_format", "user", "store", "metadata", "web_search_options", "modalities", "audio",
    };

    /// <summary>Fields that ask the provider to keep state or run tools outside the gateway's view (provider-hosted-features), when set.</summary>
    private static readonly HashSet<string> ProviderSideFields = new(StringComparer.Ordinal) { "store", "metadata", "web_search_options" };

    /// <summary>Embeddings fields.</summary>
    private static readonly HashSet<string> EmbeddingFields = new(StringComparer.Ordinal) { "model", "input", "dimensions", "encoding_format", "user" };

    /// <inheritdoc />
    public (ChatRequest Request, IReadOnlyList<string> RefusedFeatures) ParseChat(JsonElement body)
    {
        RequireObject(body);
        var refused = new List<string>();
        foreach (var property in body.EnumerateObject())
        {
            if (!ChatFields.Contains(property.Name)) throw Invalid($"Unknown field '{property.Name}'.");
            if (ProviderSideFields.Contains(property.Name) && IsSet(property.Value)) refused.Add(property.Name);
        }

        if (body.TryGetProperty("n", out var n) && !(n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var count) && count == 1)) throw Invalid("Only n = 1 is supported.");
        if (body.TryGetProperty("modalities", out var modalities) && modalities.ValueKind == JsonValueKind.Array
            && modalities.EnumerateArray().Any(m => m.GetString() != "text"))
        {
            refused.Add("modalities");
        }

        if (body.TryGetProperty("audio", out var audio) && IsSet(audio)) refused.Add("audio");

        var tools = new List<ToolDefinition>();
        if (body.TryGetProperty("tools", out var toolArray))
        {
            foreach (var tool in Array(toolArray, "tools"))
            {
                var type = tool.TryGetProperty("type", out var t) ? t.GetString() : null;
                if (type != "function")
                {
                    refused.Add($"tools[{type ?? "untyped"}]");
                    continue;
                }

                var function = Object(tool, "function");
                tools.Add(new ToolDefinition(
                    RequiredString(function, "name"),
                    OptionalString(function, "description"),
                    function.TryGetProperty("parameters", out var parameters) ? parameters.Clone() : null));
            }
        }

        var maxTokens = OptionalInt(body, "max_completion_tokens") ?? OptionalInt(body, "max_tokens");
        if (maxTokens is < 1) throw Invalid("max_tokens must be at least 1.");

        var request = new ChatRequest(
            RequiredString(body, "model"),
            [.. Array(Property(body, "messages"), "messages").Select(Message)],
            tools,
            body.TryGetProperty("tool_choice", out var toolChoice) ? toolChoice.Clone() : null,
            new SamplingParameters(
                OptionalDouble(body, "temperature"),
                OptionalDouble(body, "top_p"),
                Stops(body),
                body.TryGetProperty("seed", out var seed) && seed.ValueKind == JsonValueKind.Number ? seed.GetInt64() : null,
                OptionalDouble(body, "presence_penalty"),
                OptionalDouble(body, "frequency_penalty")),
            maxTokens,
            body.TryGetProperty("stream", out var stream) && stream.ValueKind == JsonValueKind.True,
            body.TryGetProperty("response_format", out var format) ? format.Clone() : null,
            body.TryGetProperty("stream_options", out var streamOptions) && streamOptions.ValueKind == JsonValueKind.Object
            && streamOptions.TryGetProperty("include_usage", out var includeUsage) && includeUsage.ValueKind == JsonValueKind.True);
        return (request, refused);
    }

    /// <inheritdoc />
    public EmbeddingRequest ParseEmbeddings(JsonElement body)
    {
        RequireObject(body);
        foreach (var property in body.EnumerateObject())
        {
            if (!EmbeddingFields.Contains(property.Name)) throw Invalid($"Unknown field '{property.Name}'.");
        }

        if (body.TryGetProperty("encoding_format", out var encoding) && encoding.GetString() is not (null or "float")) throw Invalid("Only encoding_format 'float' is supported.");
        var input = Property(body, "input");
        IReadOnlyList<string> inputs = input.ValueKind switch
        {
            JsonValueKind.String => [input.GetString()!],
            JsonValueKind.Array when input.EnumerateArray().All(i => i.ValueKind == JsonValueKind.String) => [.. input.EnumerateArray().Select(i => i.GetString()!)],
            _ => throw Invalid("input must be a string or an array of strings; token arrays are not supported because they cannot be inspected."),
        };
        return new EmbeddingRequest(RequiredString(body, "model"), inputs, OptionalInt(body, "dimensions"));
    }

    /// <summary>
    /// Parses one message.
    /// </summary>
    private static ChatMessage Message(JsonElement message)
    {
        RequireObject(message);
        var role = RequiredString(message, "role");
        if (!ChatRoles.All.Contains(role)) throw Invalid($"Unknown message role '{role}'.");

        var content = message.TryGetProperty("content", out var c) ? Content(c) : [];
        IReadOnlyList<ToolCall>? calls = null;
        if (message.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
        {
            calls = [.. toolCalls.EnumerateArray().Select(call =>
            {
                var function = Object(call, "function");
                return new ToolCall(RequiredString(call, "id"), RequiredString(function, "name"), OptionalString(function, "arguments") ?? "{}");
            })];
        }

        return new ChatMessage(role, content, calls, OptionalString(message, "tool_call_id"), OptionalString(message, "name"));
    }

    /// <summary>
    /// Parses message content: a string, or an array of typed parts.
    /// </summary>
    private static IReadOnlyList<ContentPart> Content(JsonElement content) => content.ValueKind switch
    {
        JsonValueKind.Null => [],
        JsonValueKind.String => [ContentPart.OfText(content.GetString()!)],
        JsonValueKind.Array => [.. content.EnumerateArray().Select(Part)],
        _ => throw Invalid("Message content must be a string or an array of parts."),
    };

    /// <summary>
    /// Parses one content part, keeping non-text parts as received for uninspectable-content.
    /// </summary>
    private static ContentPart Part(JsonElement part)
    {
        var type = RequiredString(part, "type");
        return type switch
        {
            "text" => ContentPart.OfText(RequiredString(part, "text")),
            "image_url" => new ContentPart(ContentTypes.Image, Data: part.Clone()),
            "input_audio" => new ContentPart(ContentTypes.Audio, Data: part.Clone()),
            "file" => new ContentPart(ContentTypes.File, Data: part.Clone()),
            _ => throw Invalid($"Unknown content part type '{type}'."),
        };
    }

    /// <summary>
    /// Reads <c>stop</c>: a string or an array of strings.
    /// </summary>
    private static IReadOnlyList<string>? Stops(JsonElement body) =>
        !body.TryGetProperty("stop", out var stop) || stop.ValueKind == JsonValueKind.Null
            ? null
            : stop.ValueKind == JsonValueKind.String ? [stop.GetString()!] : [.. Array(stop, "stop").Select(s => s.GetString() ?? string.Empty)];

    /// <summary>
    /// Returns whether a field asks for something (not null, false or an empty object).
    /// </summary>
    private static bool IsSet(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.False or JsonValueKind.Undefined => false,
        JsonValueKind.Object => value.EnumerateObject().Any(),
        _ => true,
    };

    /// <summary>
    /// Requires a JSON object.
    /// </summary>
    private static void RequireObject(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) throw Invalid("Expected a JSON object.");
    }

    /// <summary>
    /// Returns a required property.
    /// </summary>
    private static JsonElement Property(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value : throw Invalid($"'{name}' is required.");

    /// <summary>
    /// Returns a required object property.
    /// </summary>
    private static JsonElement Object(JsonElement element, string name)
    {
        var value = Property(element, name);
        RequireObject(value);
        return value;
    }

    /// <summary>
    /// Enumerates a required array.
    /// </summary>
    private static IEnumerable<JsonElement> Array(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : throw Invalid($"'{name}' must be an array.");

    /// <summary>
    /// Returns a required non-empty string.
    /// </summary>
    private static string RequiredString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : throw Invalid($"'{name}' is required and must be a string.");

    /// <summary>
    /// Returns an optional string.
    /// </summary>
    private static string? OptionalString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>
    /// Returns an optional integer.
    /// </summary>
    private static int? OptionalInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.TryGetInt32(out var number) ? number : throw Invalid($"'{name}' is out of range.")
            : null;

    /// <summary>
    /// Returns an optional number.
    /// </summary>
    private static double? OptionalDouble(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    /// <summary>
    /// A request_invalid refusal.
    /// </summary>
    private static LlmRejection Invalid(string message) => LlmRejection.Invalid(LlmReasons.RequestInvalid, message);
}
