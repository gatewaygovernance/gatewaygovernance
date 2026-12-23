using System.Text.Json.Nodes;

namespace Gateway.Routing.Schemas;

/// <summary>
/// Adapts tools whose output schema is not object-typed for legacy agents. Since 2026-07-28 an output schema may be any
/// JSON Schema and <c>structuredContent</c> any JSON value (SEP-2106); earlier revisions require an object. For legacy
/// agents such a schema is wrapped as <c>{"type":"object","properties":{"result":…},"required":["result"]}</c> and the
/// value as <c>{"result": value}</c>, the same shape the official SDKs use. The pinned catalog schema stays as
/// registered and is what results are validated against.
/// </summary>
public static class LegacyOutputShape
{
    /// <summary>
    /// The output schema as a legacy agent sees it.
    /// </summary>
    /// <param name="outputSchema">Registered output schema.</param>
    /// <returns>The schema node, wrapped when it is not object-typed.</returns>
    public static JsonNode? Schema(string? outputSchema)
    {
        if (outputSchema is null) return null;
        var schema = JsonNode.Parse(outputSchema);
        return schema is null || IsObjectTyped(schema) ? schema : Wrap(schema);
    }

    /// <summary>
    /// Wraps a result's <c>structuredContent</c> for a legacy agent when the tool's output schema is not object-typed.
    /// </summary>
    /// <param name="result">Result (modified in place).</param>
    /// <param name="outputSchema">Registered output schema.</param>
    public static void WrapResult(JsonObject result, string? outputSchema)
    {
        if (outputSchema is null || !result.ContainsKey("structuredContent") || IsObjectTyped(JsonNode.Parse(outputSchema))) return;
        var value = result["structuredContent"]?.DeepClone();
        result["structuredContent"] = new JsonObject { ["result"] = value };
    }

    /// <summary>
    /// Whether a schema is <c>type: "object"</c> or <c>type: ["object", "null"]</c>.
    /// </summary>
    private static bool IsObjectTyped(JsonNode? schema) => schema?["type"] switch
    {
        JsonValue value => value.TryGetValue<string>(out var type) && type == "object",
        JsonArray types => types.Count is 1 or 2 && types.Any(t => t?.GetValue<string>() == "object") && types.All(t => t?.GetValue<string>() is "object" or "null"),
        _ => false,
    };

    /// <summary>
    /// The object wrapper of a non-object schema.
    /// </summary>
    private static JsonObject Wrap(JsonNode schema) => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject { ["result"] = schema.DeepClone() },
        ["required"] = new JsonArray("result"),
    };
}
