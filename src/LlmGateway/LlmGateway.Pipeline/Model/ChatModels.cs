using System.Text.Json;

namespace LlmGateway.Pipeline.Model;

/// <summary>
/// Message roles of the internal request shape.
/// </summary>
public static class ChatRoles
{
    /// <summary>The agent's own instructions.</summary>
    public const string System = "system";

    /// <summary>Developer instructions (treated as <see cref="System"/>).</summary>
    public const string Developer = "developer";

    /// <summary>A person's or the agent's input.</summary>
    public const string User = "user";

    /// <summary>A previous model turn.</summary>
    public const string Assistant = "assistant";

    /// <summary>A tool result the agent obtained (through the MCP gateway) and returns to the model.</summary>
    public const string Tool = "tool";

    /// <summary>Every role.</summary>
    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal) { System, Developer, User, Assistant, Tool };
}

/// <summary>
/// Content part types. Only <see cref="Text"/> can be inspected by the guardrail (uninspectable-content).
/// </summary>
public static class ContentTypes
{
    /// <summary>Text.</summary>
    public const string Text = "text";

    /// <summary>An image.</summary>
    public const string Image = "image";

    /// <summary>Audio.</summary>
    public const string Audio = "audio";

    /// <summary>A file.</summary>
    public const string File = "file";
}

/// <summary>
/// One part of a message.
/// </summary>
/// <param name="Type">Part type (see <see cref="ContentTypes"/>).</param>
/// <param name="Text">Text, for text parts.</param>
/// <param name="Data">The part as received, for non-text parts the gateway forwards unchanged.</param>
public sealed record ContentPart(string Type, string? Text = null, JsonElement? Data = null)
{
    /// <summary>
    /// A text part.
    /// </summary>
    /// <param name="text">Text.</param>
    /// <returns>The part.</returns>
    public static ContentPart OfText(string text) => new(ContentTypes.Text, text);
}

/// <summary>
/// A tool call the model asked for. The gateway never executes it (ADR-0017 decision 2).
/// </summary>
/// <param name="Id">Call id.</param>
/// <param name="Name">Function name.</param>
/// <param name="Arguments">Arguments as JSON text.</param>
public sealed record ToolCall(string Id, string Name, string Arguments);

/// <summary>
/// One message.
/// </summary>
/// <param name="Role">Role (see <see cref="ChatRoles"/>).</param>
/// <param name="Content">Content parts.</param>
/// <param name="ToolCalls">Tool calls, on assistant messages.</param>
/// <param name="ToolCallId">The call a tool message answers.</param>
/// <param name="Name">Optional participant name.</param>
public sealed record ChatMessage(
    string Role,
    IReadOnlyList<ContentPart> Content,
    IReadOnlyList<ToolCall>? ToolCalls = null,
    string? ToolCallId = null,
    string? Name = null)
{
    /// <summary>The text parts joined, or <c>null</c> when the message has none.</summary>
    public string? Text => Content.Any(p => p.Type == ContentTypes.Text)
        ? string.Concat(Content.Where(p => p.Type == ContentTypes.Text).Select(p => p.Text))
        : null;
}

/// <summary>
/// A function the model may call.
/// </summary>
/// <param name="Name">Function name.</param>
/// <param name="Description">Description.</param>
/// <param name="Parameters">JSON Schema of the arguments.</param>
public sealed record ToolDefinition(string Name, string? Description, JsonElement? Parameters);

/// <summary>
/// Sampling parameters, passed to the provider unchanged.
/// </summary>
/// <param name="Temperature">Temperature.</param>
/// <param name="TopP">Nucleus sampling.</param>
/// <param name="Stop">Stop sequences.</param>
/// <param name="Seed">Seed.</param>
/// <param name="PresencePenalty">Presence penalty.</param>
/// <param name="FrequencyPenalty">Frequency penalty.</param>
public sealed record SamplingParameters(
    double? Temperature = null,
    double? TopP = null,
    IReadOnlyList<string>? Stop = null,
    long? Seed = null,
    double? PresencePenalty = null,
    double? FrequencyPenalty = null);

/// <summary>
/// A chat request in the internal shape every inbound surface maps onto (ADR-0017 decision 3).
/// </summary>
/// <param name="Model">Requested model: a catalog key, optionally pinned as <c>key@version</c>.</param>
/// <param name="Messages">Messages.</param>
/// <param name="Tools">Functions the model may call.</param>
/// <param name="ToolChoice">Tool choice, passed through.</param>
/// <param name="Sampling">Sampling parameters.</param>
/// <param name="MaxOutputTokens">Output limit; the binding's default applies when omitted.</param>
/// <param name="Stream">Whether the response is streamed.</param>
/// <param name="ResponseFormat">Response format, passed through.</param>
/// <param name="IncludeUsage">Whether a streamed response ends with a usage chunk (<c>stream_options.include_usage</c>).</param>
public sealed record ChatRequest(
    string Model,
    IReadOnlyList<ChatMessage> Messages,
    IReadOnlyList<ToolDefinition> Tools,
    JsonElement? ToolChoice,
    SamplingParameters Sampling,
    int? MaxOutputTokens,
    bool Stream,
    JsonElement? ResponseFormat = null,
    bool IncludeUsage = false);

/// <summary>
/// Token usage as the provider reported it.
/// </summary>
/// <param name="InputTokens">Input tokens, including cached ones.</param>
/// <param name="OutputTokens">Output tokens, including reasoning tokens.</param>
/// <param name="CachedInputTokens">Input tokens served from the provider's cache.</param>
public sealed record TokenUsage(long InputTokens, long OutputTokens, long CachedInputTokens = 0)
{
    /// <summary>Input plus output.</summary>
    public long Total => InputTokens + OutputTokens;
}

/// <summary>
/// One generated choice.
/// </summary>
/// <param name="Index">Choice index.</param>
/// <param name="Message">The assistant message.</param>
/// <param name="FinishReason">Why generation stopped.</param>
public sealed record ChatChoice(int Index, ChatMessage Message, string? FinishReason);

/// <summary>
/// A provider's answer.
/// </summary>
/// <param name="UpstreamModel">Model the provider reports it used.</param>
/// <param name="Choices">Choices.</param>
/// <param name="Usage">Usage, when reported.</param>
public sealed record ChatCompletion(string UpstreamModel, IReadOnlyList<ChatChoice> Choices, TokenUsage? Usage);

/// <summary>
/// Operations the gateway serves.
/// </summary>
public static class LlmOperations
{
    /// <summary>Chat completion.</summary>
    public const string Chat = "chat";

    /// <summary>Embeddings.</summary>
    public const string Embeddings = "embeddings";

    /// <summary>Listing the caller's models.</summary>
    public const string Models = "models";
}
