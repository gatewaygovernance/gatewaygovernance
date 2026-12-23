using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Platform.Security.Manifests;

/// <summary>
/// Canonical JSON (sorted object keys, no insignificant whitespace) so semantically identical documents hash
/// identically regardless of key order or formatting. Used for tool-manifest pinning by both the registry (when a
/// server registers) and gateways (when a server advertises its tools).
/// </summary>
public static class CanonicalJson
{
    /// <summary>
    /// Parses and re-serializes a JSON document canonically.
    /// </summary>
    /// <param name="json">JSON text.</param>
    /// <returns>Canonical JSON text.</returns>
    /// <exception cref="System.Text.Json.JsonException">When the text is not valid JSON.</exception>
    public static string Canonicalize(string json) => Canonicalize(JsonNode.Parse(json));

    /// <summary>
    /// Serializes a node canonically.
    /// </summary>
    /// <param name="node">JSON node (may be null).</param>
    /// <returns>Canonical JSON text.</returns>
    public static string Canonicalize(JsonNode? node) => Sort(node)?.ToJsonString() ?? "null";

    /// <summary>
    /// Returns the lower-case hex SHA-256 of the canonical form of several JSON values, framed so boundaries are unambiguous.
    /// </summary>
    /// <param name="parts">JSON nodes to hash in order.</param>
    /// <returns>Hex digest.</returns>
    public static string Hash(params JsonNode?[] parts) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Canonicalize(new JsonArray(parts.Select(Sort).ToArray())))));

    /// <summary>
    /// Returns a deep copy of the node with object properties sorted by ordinal key.
    /// </summary>
    private static JsonNode? Sort(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => KeyValuePair.Create(p.Key, Sort(p.Value)))),
        JsonArray array => new JsonArray(array.Select(Sort).ToArray()),
        null => null,
        _ => node.DeepClone(),
    };
}

/// <summary>
/// The pinned identity of a tool (MCP tool-poisoning / "rug-pull" defense, C7): hash of its name, description and
/// schemas in canonical form. Any change to what the model reads about a tool changes the hash.
/// </summary>
public static class ToolManifestHash
{
    /// <summary>
    /// Computes the manifest hash.
    /// </summary>
    /// <param name="name">Tool name.</param>
    /// <param name="description">Description.</param>
    /// <param name="inputSchema">Input schema.</param>
    /// <param name="outputSchema">Output schema, if any.</param>
    /// <returns>Hex SHA-256.</returns>
    public static string Compute(string name, string? description, JsonNode? inputSchema, JsonNode? outputSchema) =>
        CanonicalJson.Hash(JsonValue.Create(name), JsonValue.Create(description ?? string.Empty), inputSchema, outputSchema);

    /// <summary>
    /// Computes the manifest hash from schema text.
    /// </summary>
    /// <param name="name">Tool name.</param>
    /// <param name="description">Description.</param>
    /// <param name="inputSchema">Input schema JSON.</param>
    /// <param name="outputSchema">Output schema JSON, if any.</param>
    /// <returns>Hex SHA-256.</returns>
    public static string Compute(string name, string? description, string inputSchema, string? outputSchema) =>
        Compute(name, description, JsonNode.Parse(inputSchema), outputSchema is null ? null : JsonNode.Parse(outputSchema));
}
