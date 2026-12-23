using System.Globalization;
using System.Text.Json.Nodes;
using LlmGateway.Pipeline;
using LlmGateway.Pipeline.Errors;
using LlmGateway.Pipeline.Model;
using Platform.Policy;

namespace LlmGateway.Host.Surfaces;

/// <summary>
/// Writes responses in the OpenAI-compatible shape. The model is reported as the catalog key and version the agent
/// routed to, and refusals use the provider error body with the gateway reason as <c>code</c>, so agent SDKs surface
/// them without custom client code (ADR-0017 decision 2).
/// </summary>
public static class OpenAiResponses
{
    /// <summary>
    /// Writes a chat completion.
    /// </summary>
    /// <param name="context">Call context, completed.</param>
    /// <returns>The body.</returns>
    public static JsonObject Completion(LlmContext context)
    {
        var completion = context.Completion ?? throw new InvalidOperationException("No completion.");
        var body = new JsonObject
        {
            ["id"] = context.RequestId,
            ["object"] = "chat.completion",
            ["created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["model"] = ModelName(context),
            ["choices"] = new JsonArray([.. completion.Choices.Select(c => (JsonNode)new JsonObject
            {
                ["index"] = c.Index,
                ["message"] = Message(c.Message),
                ["finish_reason"] = c.FinishReason,
            })]),
        };
        if (context.Usage is { } usage) body["usage"] = Usage(usage);
        return body;
    }

    /// <summary>
    /// Writes embeddings.
    /// </summary>
    /// <param name="context">Call context, completed.</param>
    /// <returns>The body.</returns>
    public static JsonObject Embeddings(LlmContext context)
    {
        var result = context.Embeddings ?? throw new InvalidOperationException("No embeddings.");
        var body = new JsonObject
        {
            ["object"] = "list",
            ["model"] = ModelName(context),
            ["data"] = new JsonArray([.. result.Vectors.Select((v, i) => (JsonNode)new JsonObject
            {
                ["object"] = "embedding",
                ["index"] = i,
                ["embedding"] = new JsonArray([.. v.Select(x => (JsonNode?)JsonValue.Create(x))]),
            })]),
        };
        if (context.Usage is { } usage) body["usage"] = new JsonObject { ["prompt_tokens"] = usage.InputTokens, ["total_tokens"] = usage.InputTokens };
        return body;
    }

    /// <summary>
    /// Writes the caller's allowlist as a model list.
    /// </summary>
    /// <param name="allowlist">Allowlist.</param>
    /// <returns>The body.</returns>
    public static JsonObject Models(ModelAllowlist allowlist) => new()
    {
        ["object"] = "list",
        ["data"] = new JsonArray([.. allowlist.Models.SelectMany(m => m.Versions.Select(v => $"{m.Key}@{v}").Prepend(m.Key)).Select(id => (JsonNode)new JsonObject
        {
            ["id"] = id,
            ["object"] = "model",
            ["owned_by"] = "llm-gateway",
        })]),
    };

    /// <summary>
    /// Writes a refusal.
    /// </summary>
    /// <param name="rejection">Refusal.</param>
    /// <returns>The body.</returns>
    public static JsonObject Error(LlmRejection rejection) => new()
    {
        ["error"] = new JsonObject
        {
            ["type"] = ErrorType(rejection.Status),
            ["code"] = rejection.Reason,
            ["message"] = rejection.Message,
            ["param"] = null,
            ["class"] = LlmReasonClasses.ClassOf(rejection.Reason),
        },
    };

    /// <summary>
    /// Writes a message.
    /// </summary>
    /// <param name="message">Message.</param>
    /// <returns>The JSON message.</returns>
    public static JsonObject Message(ChatMessage message)
    {
        var node = new JsonObject { ["role"] = message.Role, ["content"] = message.Text };
        if (message.ToolCalls is { Count: > 0 } calls)
        {
            node["tool_calls"] = new JsonArray([.. calls.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.Id,
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Arguments },
            })]);
        }

        return node;
    }

    /// <summary>
    /// Writes usage.
    /// </summary>
    /// <param name="usage">Usage.</param>
    /// <returns>The JSON usage.</returns>
    public static JsonObject Usage(TokenUsage usage) => new()
    {
        ["prompt_tokens"] = usage.InputTokens,
        ["completion_tokens"] = usage.OutputTokens,
        ["total_tokens"] = usage.Total,
        ["prompt_tokens_details"] = new JsonObject { ["cached_tokens"] = usage.CachedInputTokens },
    };

    /// <summary>
    /// The model name reported to the agent: the catalog key and version, never the provider's id.
    /// </summary>
    /// <param name="context">Call context.</param>
    /// <returns><c>key@version</c>.</returns>
    public static string ModelName(LlmContext context) => context.Route is { } route ? $"{route.ModelKey}@{route.Version}" : string.Empty;

    /// <summary>
    /// Maps a status to the OpenAI error type.
    /// </summary>
    private static string ErrorType(int status) => status switch
    {
        400 or 404 or 413 => "invalid_request_error",
        401 => "authentication_error",
        403 => "permission_error",
        429 => "rate_limit_error",
        _ => "api_error",
    };

    /// <summary>
    /// Formats a <c>Retry-After</c> value.
    /// </summary>
    /// <param name="retryAfter">Wait.</param>
    /// <returns>Whole seconds, at least one.</returns>
    public static string RetryAfter(TimeSpan retryAfter) => Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
}
