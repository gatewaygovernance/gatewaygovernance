using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Platform.Policy;

namespace Gateway.Routing.Schemas;

/// <summary>
/// Validates tool arguments and structured results against the tool's registered JSON Schemas (MG-F05, plan item 5.4).
/// Compiled schemas are cached by manifest hash. Errors name locations and failed keywords, never values, so they are
/// safe to return to agents and to log. Schemas cannot pull remote documents (no network fetches from <c>$ref</c>).
/// </summary>
public sealed class ToolSchemaValidator
{
    /// <summary>Most errors reported per payload.</summary>
    private const int MaxErrors = 10;

    /// <summary>Longest accepted prompt argument value.</summary>
    private const int MaxPromptArgumentLength = 8192;

    /// <summary>
    /// MCP's default dialect is JSON Schema 2020-12, which ignores unknown keywords (extension keywords such as
    /// <c>x-mcp-header</c> must not break validation). Schemas declaring another dialect with <c>$schema</c> keep it.
    /// </summary>
    private static readonly BuildOptions Build = new() { Dialect = Dialect.Draft202012 };

    private readonly ConcurrentDictionary<string, JsonSchema> _schemas = new(StringComparer.Ordinal);

    /// <summary>
    /// Validates tool arguments against the input schema.
    /// </summary>
    /// <param name="tool">Catalog tool.</param>
    /// <param name="arguments">Arguments (absent means an empty object).</param>
    /// <returns>Errors (empty when valid).</returns>
    public IReadOnlyList<string> ValidateArguments(CatalogToolDto tool, JsonNode? arguments) =>
        Validate(Schema($"in:{tool.ManifestHash}", tool.InputSchema), arguments ?? new JsonObject());

    /// <summary>
    /// Validates <c>prompts/get</c> arguments against the prompt's pinned declaration: every value a string of bounded
    /// length, required arguments present, no undeclared arguments (argument smuggling).
    /// </summary>
    /// <param name="prompt">Catalog prompt.</param>
    /// <param name="arguments">Arguments (absent means none).</param>
    /// <returns>Errors (empty when valid).</returns>
    public IReadOnlyList<string> ValidatePromptArguments(CatalogPromptDto prompt, JsonNode? arguments) =>
        Validate(Schema($"prompt:{prompt.ManifestHash}", PromptArgumentsSchema(prompt)), arguments ?? new JsonObject());

    /// <summary>
    /// Validates a tool result against the output schema, when the tool declares one. Per MCP, such a tool must return
    /// <c>structuredContent</c>; a missing one is an error.
    /// </summary>
    /// <param name="tool">Catalog tool.</param>
    /// <param name="result">Tool result.</param>
    /// <returns>Errors (empty when valid or when no output schema is declared).</returns>
    public IReadOnlyList<string> ValidateResult(CatalogToolDto tool, JsonNode result)
    {
        if (tool.OutputSchema is null || result["isError"]?.GetValue<bool>() == true) return [];
        return result["structuredContent"] is { } structured
            ? Validate(Schema($"out:{tool.ManifestHash}", tool.OutputSchema), structured)
            : ["/structuredContent: required by the tool's output schema"];
    }

    /// <summary>
    /// The JSON Schema equivalent of a prompt's argument declaration.
    /// </summary>
    private static string PromptArgumentsSchema(CatalogPromptDto prompt) => new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject(prompt.Arguments.Select(a =>
            KeyValuePair.Create(a.Name, (JsonNode?)new JsonObject { ["type"] = "string", ["maxLength"] = MaxPromptArgumentLength }))),
        ["required"] = new JsonArray(prompt.Arguments.Where(a => a.Required).Select(a => (JsonNode?)a.Name).ToArray()),
        ["additionalProperties"] = false,
    }.ToJsonString();

    /// <summary>
    /// Returns the compiled schema for a key, compiling it once.
    /// </summary>
    private JsonSchema Schema(string key, string text) => _schemas.GetOrAdd(key, _ => JsonSchema.FromText(text, Build));

    /// <summary>
    /// Evaluates an instance and flattens failures into location messages.
    /// </summary>
    private static IReadOnlyList<string> Validate(JsonSchema schema, JsonNode instance)
    {
        using var document = JsonDocument.Parse(instance.ToJsonString());
        var results = schema.Evaluate(document.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
        if (results.IsValid) return [];

        var errors = (results.Details ?? [])
            .Where(d => d.Errors is { Count: > 0 })
            .SelectMany(d => d.Errors!.Keys.Select(keyword => $"{Location(d.InstanceLocation.ToString())}: failed '{keyword}'"))
            .Distinct(StringComparer.Ordinal)
            .Take(MaxErrors)
            .ToList();
        return errors.Count > 0 ? errors : ["/: does not match the schema"];
    }

    /// <summary>
    /// Renders an instance location (root as "/").
    /// </summary>
    private static string Location(string pointer) => string.IsNullOrEmpty(pointer) ? "/" : pointer;
}
