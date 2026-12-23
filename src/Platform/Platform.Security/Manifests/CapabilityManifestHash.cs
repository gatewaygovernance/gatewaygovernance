using System.Text.Json.Nodes;

namespace Platform.Security.Manifests;

/// <summary>
/// One prompt argument as it appears in a manifest.
/// </summary>
/// <param name="Name">Argument name.</param>
/// <param name="Description">Description, if any.</param>
/// <param name="Required">Whether the argument is required.</param>
public sealed record PromptArgumentManifest(string Name, string? Description, bool Required);

/// <summary>
/// The pinned identity of a prompt: hash of its name, description and arguments in canonical form. Prompts are
/// instructions the agent's model reads, so any change to them is a change the registry must review (rug-pull defense,
/// as for tools). Optional fields are normalized (absent description, <c>required: false</c>) so equivalent
/// declarations hash identically.
/// </summary>
public static class PromptManifestHash
{
    /// <summary>
    /// Computes the hash of a declared prompt.
    /// </summary>
    /// <param name="name">Prompt name.</param>
    /// <param name="description">Description.</param>
    /// <param name="arguments">Arguments, in declared order.</param>
    /// <returns>Hex SHA-256.</returns>
    public static string Compute(string name, string? description, IEnumerable<PromptArgumentManifest> arguments) =>
        CanonicalJson.Hash(
            JsonValue.Create("prompt"),
            JsonValue.Create(name),
            JsonValue.Create(description ?? string.Empty),
            new JsonArray(arguments.Select(a => (JsonNode?)Argument(a)).ToArray()));

    /// <summary>
    /// Computes the hash of a prompt as a server advertises it in <c>prompts/list</c>.
    /// </summary>
    /// <param name="descriptor">Advertised prompt.</param>
    /// <returns>Hex SHA-256.</returns>
    public static string ComputeAdvertised(JsonObject descriptor) =>
        Compute(
            Text(descriptor["name"]) ?? string.Empty,
            Text(descriptor["description"]),
            (descriptor["arguments"] as JsonArray ?? []).OfType<JsonObject>().Select(a =>
                new PromptArgumentManifest(Text(a["name"]) ?? string.Empty, Text(a["description"]), a["required"] is JsonValue r && r.TryGetValue<bool>(out var required) && required)));

    /// <summary>
    /// The canonical form of an argument.
    /// </summary>
    private static JsonObject Argument(PromptArgumentManifest argument)
    {
        var node = new JsonObject { ["name"] = argument.Name };
        if (!string.IsNullOrEmpty(argument.Description)) node["description"] = argument.Description;
        if (argument.Required) node["required"] = true;
        return node;
    }

    /// <summary>
    /// A string value, or <c>null</c>.
    /// </summary>
    internal static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}

/// <summary>
/// The pinned identity of a resource or resource template: hash of its name, URI or URI template, description and MIME
/// type in canonical form.
/// </summary>
public static class ResourceManifestHash
{
    /// <summary>
    /// Computes the hash of a declared resource.
    /// </summary>
    /// <param name="name">Resource name.</param>
    /// <param name="uri">Static URI (exactly one of <paramref name="uri"/> and <paramref name="uriTemplate"/>).</param>
    /// <param name="uriTemplate">URI template.</param>
    /// <param name="description">Description, if any.</param>
    /// <param name="mimeType">MIME type, if any.</param>
    /// <returns>Hex SHA-256.</returns>
    public static string Compute(string name, string? uri, string? uriTemplate, string? description, string? mimeType) =>
        CanonicalJson.Hash(
            JsonValue.Create(uri is not null ? "resource" : "resource-template"),
            JsonValue.Create(name),
            JsonValue.Create(uri ?? uriTemplate ?? string.Empty),
            JsonValue.Create(description ?? string.Empty),
            JsonValue.Create(mimeType ?? string.Empty));

    /// <summary>
    /// Computes the hash of a resource (from <c>resources/list</c>) or template (from <c>resources/templates/list</c>)
    /// as a server advertises it.
    /// </summary>
    /// <param name="descriptor">Advertised resource or template.</param>
    /// <returns>Hex SHA-256.</returns>
    public static string ComputeAdvertised(JsonObject descriptor) =>
        Compute(
            PromptManifestHash.Text(descriptor["name"]) ?? string.Empty,
            PromptManifestHash.Text(descriptor["uri"]),
            PromptManifestHash.Text(descriptor["uriTemplate"]),
            PromptManifestHash.Text(descriptor["description"]),
            PromptManifestHash.Text(descriptor["mimeType"]));
}
