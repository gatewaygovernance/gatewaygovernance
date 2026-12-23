using System.Text.Json;
using System.Text.Json.Nodes;

namespace Agent.Sdk.Gateways;

/// <summary>
/// One message of a conversation, in the OpenAI-compatible shape the LLM gateway speaks.
/// </summary>
/// <param name="Role"><c>system</c>, <c>user</c>, <c>assistant</c> or <c>tool</c>.</param>
/// <param name="Content">Text, if any.</param>
/// <param name="ToolCalls">Tool calls the assistant requested.</param>
/// <param name="ToolCallId">For a tool message: the call it answers.</param>
public sealed record ChatMessage(string Role, string? Content, IReadOnlyList<ToolCall>? ToolCalls = null, string? ToolCallId = null)
{
    /// <summary>
    /// Writes the message for a request.
    /// </summary>
    /// <returns>The JSON message.</returns>
    public JsonObject ToJson()
    {
        var node = new JsonObject { ["role"] = Role, ["content"] = Content };
        if (ToolCalls is { Count: > 0 } calls)
        {
            node["tool_calls"] = new JsonArray([.. calls.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.Id,
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Arguments },
            })]);
        }

        if (ToolCallId is not null) node["tool_call_id"] = ToolCallId;
        return node;
    }
}

/// <summary>
/// A tool call the model requested.
/// </summary>
/// <param name="Id">Call id.</param>
/// <param name="Name">Tool name.</param>
/// <param name="Arguments">Arguments (JSON text).</param>
public sealed record ToolCall(string Id, string Name, string Arguments);

/// <summary>
/// A tool offered to the model.
/// </summary>
/// <param name="Name">Tool name.</param>
/// <param name="Description">Description.</param>
/// <param name="Parameters">Input schema.</param>
public sealed record ToolDefinition(string Name, string? Description, JsonElement Parameters)
{
    /// <summary>
    /// Writes the tool for a request.
    /// </summary>
    /// <returns>The JSON tool.</returns>
    public JsonObject ToJson() => new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = Name,
            ["description"] = Description,
            ["parameters"] = JsonNode.Parse(Parameters.GetRawText()),
        },
    };
}

/// <summary>
/// The model's reply to one call.
/// </summary>
/// <param name="Message">The assistant message.</param>
/// <param name="FinishReason">Why generation stopped.</param>
/// <param name="TotalTokens">Tokens the call used, as the gateway reported them.</param>
public sealed record ModelReply(ChatMessage Message, string? FinishReason, long TotalTokens);
