using System.Text.Json.Nodes;

namespace McpServer.Sdk.Projection;

/// <summary>
/// Aligns an output schema with persona projection and de-identification: a property some callers do not receive
/// cannot be required, or a projected result would fail the gateway's schema check. Everything else in the schema is unchanged.
/// </summary>
public static class ProjectionSchema
{
    /// <summary>
    /// Removes projected properties from <c>required</c>, at any depth.
    /// </summary>
    /// <param name="schema">Output schema (changed in place).</param>
    /// <param name="shape">The result type's projection rules.</param>
    public static void Relax(JsonNode? schema, ResultShape shape)
    {
        if (schema is not JsonObject node) return;
        if (shape.Items is { } items)
        {
            Relax(node["items"], items);
            Relax(node["additionalProperties"], items);
            return;
        }

        var properties = node["properties"] as JsonObject;
        var required = node["required"] as JsonArray;
        foreach (var (name, field) in shape.Fields)
        {
            if (field.IsWithheld && required?.FirstOrDefault(r => r?.GetValue<string>() == name) is { } entry) required.Remove(entry);
            if (field.Shape is { } nested && properties?[name] is { } property) Relax(property, nested);
        }
    }
}
