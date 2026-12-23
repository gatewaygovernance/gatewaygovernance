using System.Text.Json;
using System.Text.Json.Nodes;

namespace Gateway.Inspection;

/// <summary>
/// Rebuilds what a server returns from the fields each result type defines, before inspection, so the agent receives
/// only what <see cref="ResultSegments"/> inspects. <c>_meta</c> and unknown fields are dropped at every level; content
/// blocks and resource contents are rebuilt by <see cref="ContentAllowlist"/>.
/// <list type="bullet">
/// <item>Tool results: <c>content</c>, <c>structuredContent</c> (any JSON value, inspected in full) and a boolean
/// <c>isError</c>.</item>
/// <item>Prompts: <c>description</c> and <c>messages</c> (<c>user</c> or <c>assistant</c> role, content).</item>
/// <item>Resource reads: <c>contents</c>.</item>
/// </list>
/// </summary>
public static class ResultAllowlist
{
    /// <summary>
    /// Rebuilds a <c>tools/call</c> result.
    /// </summary>
    /// <param name="result">Result as the server sent it.</param>
    /// <returns>The rebuilt result.</returns>
    public static JsonObject Tool(JsonObject result)
    {
        var rebuilt = new JsonObject { ["content"] = ContentAllowlist.Blocks(result["content"]) };
        if (result.TryGetPropertyValue("structuredContent", out var structured)) rebuilt["structuredContent"] = structured?.DeepClone();
        if (result["isError"] is JsonValue isError && isError.GetValueKind() is JsonValueKind.True or JsonValueKind.False) rebuilt["isError"] = isError.GetValue<bool>();
        return rebuilt;
    }

    /// <summary>
    /// Rebuilds a <c>prompts/get</c> result.
    /// </summary>
    /// <param name="result">Result as the server sent it.</param>
    /// <returns>The rebuilt result.</returns>
    public static JsonObject Prompt(JsonObject result)
    {
        var rebuilt = new JsonObject();
        if (ContentAllowlist.String(result, "description") is { } description) rebuilt["description"] = description;
        rebuilt["messages"] = new JsonArray([.. (result["messages"] as JsonArray ?? []).Select(Message).Where(m => m is not null)]);
        return rebuilt;
    }

    /// <summary>
    /// Rebuilds a <c>resources/read</c> result.
    /// </summary>
    /// <param name="result">Result as the server sent it.</param>
    /// <returns>The rebuilt result.</returns>
    public static JsonObject Resource(JsonObject result) =>
        new() { ["contents"] = new JsonArray([.. (result["contents"] as JsonArray ?? []).Select(ContentAllowlist.ResourceContents).Where(c => c is not null)]) };

    /// <summary>
    /// Rebuilds one prompt message, or returns <c>null</c> when its role or content is not valid.
    /// </summary>
    private static JsonObject? Message(JsonNode? node)
    {
        if (node is not JsonObject message) return null;
        var role = ContentAllowlist.String(message, "role");
        if (role is not ("user" or "assistant")) return null;

        JsonNode? content = message["content"] switch
        {
            JsonObject item => ContentAllowlist.Block(item),
            JsonArray items => ContentAllowlist.Blocks(items),
            _ => null,
        };
        return content is null ? null : new JsonObject { ["role"] = role, ["content"] = content };
    }
}
