using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Gateway.Inspection;

/// <summary>
/// Rebuilds MCP content blocks and resource contents from the fields the specification defines, so nothing a server
/// adds (<c>_meta</c>, <c>icons</c>, unknown fields, malformed values) reaches the agent uninspected. Blocks of an
/// unknown type, or missing a required field, are dropped. Annotations keep only their closed values (audience roles,
/// a 0-1 priority, a re-formatted timestamp), which carry no server text.
/// </summary>
public static class ContentAllowlist
{
    /// <summary>
    /// Rebuilds one content block: <c>text</c>, <c>image</c>, <c>audio</c>, <c>resource_link</c> or <c>resource</c>.
    /// </summary>
    /// <param name="node">Block as the server sent it.</param>
    /// <returns>The rebuilt block, or <c>null</c> when it is dropped.</returns>
    public static JsonObject? Block(JsonNode? node)
    {
        if (node is not JsonObject item) return null;
        var type = String(item, "type");
        var block = type switch
        {
            "text" => String(item, "text") is { } text ? new JsonObject { ["type"] = type, ["text"] = text } : null,
            "image" or "audio" => String(item, "data") is { } data && String(item, "mimeType") is { } mimeType && MediaTypes.IsValid(mimeType)
                ? new JsonObject { ["type"] = type, ["data"] = data, ["mimeType"] = mimeType }
                : null,
            "resource_link" => ResourceLink(item),
            "resource" => ResourceContents(item["resource"]) is { } resource ? new JsonObject { ["type"] = type, ["resource"] = resource } : null,
            _ => null,
        };
        if (block is not null && Annotations(item["annotations"]) is { } annotations) block["annotations"] = annotations;
        return block;
    }

    /// <summary>
    /// Rebuilds a list of content blocks, dropping the ones <see cref="Block"/> refuses.
    /// </summary>
    /// <param name="node">Array as the server sent it.</param>
    /// <returns>The rebuilt array (empty when the node is not an array).</returns>
    public static JsonArray Blocks(JsonNode? node) =>
        new([.. (node as JsonArray ?? []).Select(Block).Where(b => b is not null)]);

    /// <summary>
    /// Rebuilds one resource contents item (embedded or read): <c>uri</c>, an optional valid <c>mimeType</c>, and
    /// <c>text</c> or <c>blob</c>.
    /// </summary>
    /// <param name="node">Contents as the server sent them.</param>
    /// <returns>The rebuilt contents, or <c>null</c> when they are dropped.</returns>
    public static JsonObject? ResourceContents(JsonNode? node)
    {
        if (node is not JsonObject item || String(item, "uri") is not { } uri) return null;
        var contents = new JsonObject { ["uri"] = uri };
        if (String(item, "mimeType") is { } mimeType && MediaTypes.IsValid(mimeType)) contents["mimeType"] = mimeType;
        if (String(item, "text") is { } text) contents["text"] = text;
        else if (String(item, "blob") is { } blob) contents["blob"] = blob;
        else return null;
        return contents;
    }

    /// <summary>
    /// The string value of a property, or <c>null</c> when it is missing or not a string.
    /// </summary>
    /// <param name="owner">Object.</param>
    /// <param name="key">Property name.</param>
    /// <returns>The string.</returns>
    public static string? String(JsonObject owner, string key) =>
        owner[key] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    /// <summary>
    /// Rebuilds a resource link: <c>uri</c> and <c>name</c>, optional <c>title</c>, <c>description</c>,
    /// <c>mimeType</c> and <c>size</c>.
    /// </summary>
    private static JsonObject? ResourceLink(JsonObject item)
    {
        if (String(item, "uri") is not { } uri || String(item, "name") is not { } name) return null;
        var link = new JsonObject { ["type"] = "resource_link", ["uri"] = uri, ["name"] = name };
        if (String(item, "title") is { } title) link["title"] = title;
        if (String(item, "description") is { } description) link["description"] = description;
        if (String(item, "mimeType") is { } mimeType && MediaTypes.IsValid(mimeType)) link["mimeType"] = mimeType;
        if (item["size"] is JsonValue size && size.GetValueKind() == JsonValueKind.Number && size.TryGetValue<long>(out var bytes) && bytes >= 0) link["size"] = bytes;
        return link;
    }

    /// <summary>
    /// Rebuilds annotations from their closed values, or returns <c>null</c> when none remain.
    /// </summary>
    private static JsonObject? Annotations(JsonNode? node)
    {
        if (node is not JsonObject item) return null;
        var annotations = new JsonObject();
        if (item["audience"] is JsonArray audience)
        {
            var roles = audience.OfType<JsonValue>().Where(r => r.GetValueKind() == JsonValueKind.String).Select(r => r.GetValue<string>())
                .Where(r => r is "user" or "assistant").Distinct(StringComparer.Ordinal);
            annotations["audience"] = new JsonArray([.. roles.Select(r => (JsonNode?)r)]);
        }

        if (item["priority"] is JsonValue priority && priority.GetValueKind() == JsonValueKind.Number && priority.TryGetValue<double>(out var value) && value is >= 0 and <= 1)
        {
            annotations["priority"] = value;
        }

        if (String(item, "lastModified") is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var modified))
        {
            annotations["lastModified"] = modified.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        }

        return annotations.Count == 0 ? null : annotations;
    }
}
