using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Platform.Security.Mcp;

/// <summary>
/// One tool parameter mirrored into an HTTP header (<c>x-mcp-header</c> in the tool's input schema).
/// </summary>
/// <param name="Name">Header name portion; the header is <c>Mcp-Param-{Name}</c>.</param>
/// <param name="Path">Chain of <c>properties</c> keys from the schema root to the parameter.</param>
public sealed record McpParamHeader(string Name, IReadOnlyList<string> Path)
{
    /// <summary>Full header name.</summary>
    public string HeaderName => McpParamHeaderAnnotations.HeaderPrefix + Name;

    /// <summary>
    /// Reads the parameter's header string from tool arguments.
    /// </summary>
    /// <param name="arguments">Tool arguments.</param>
    /// <returns>The value as a header string, or <c>null</c> when absent or <c>null</c> (the header is then omitted).</returns>
    public string? ValueIn(JsonNode? arguments)
    {
        var node = arguments;
        foreach (var key in Path)
        {
            node = node is JsonObject obj ? obj[key] : null;
            if (node is null) return null;
        }

        return McpHeaderValues.ToHeaderString(node);
    }
}

/// <summary>
/// Reads and validates <c>x-mcp-header</c> annotations (MCP 2026-07-28, SEP-2243). The registry rejects tools whose
/// annotations break the rules (clients must exclude such tools); gateways use the annotations to validate agents'
/// <c>Mcp-Param-*</c> headers against the body and to mirror parameters when calling backends.
/// </summary>
public static partial class McpParamHeaderAnnotations
{
    /// <summary>Schema extension keyword.</summary>
    public const string Keyword = "x-mcp-header";

    /// <summary>Header name prefix.</summary>
    public const string HeaderPrefix = "Mcp-Param-";

    /// <summary>Largest safe JavaScript integer, the bound for integer parameters mirrored into headers.</summary>
    public const long MaxSafeInteger = 9_007_199_254_740_991;

    private static readonly string[] NonPropertyKeywords =
        ["items", "prefixItems", "additionalProperties", "patternProperties", "oneOf", "anyOf", "allOf", "not", "if", "then", "else", "$defs", "definitions", "dependentSchemas", "contains", "unevaluatedProperties", "unevaluatedItems", "propertyNames"];

    /// <summary>
    /// Extracts the annotated parameters of an input schema and reports every rule violation.
    /// </summary>
    /// <param name="inputSchema">Tool input schema.</param>
    /// <param name="errors">Violations (empty when the annotations are valid).</param>
    /// <returns>Valid annotations, in schema order.</returns>
    public static IReadOnlyList<McpParamHeader> Read(JsonNode? inputSchema, out IReadOnlyList<string> errors)
    {
        var found = new List<McpParamHeader>();
        var problems = new List<string>();
        Walk(inputSchema, [], reachable: true, found, problems);

        foreach (var duplicate in found.GroupBy(h => h.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            problems.Add($"x-mcp-header '{duplicate.Key}' is used more than once");
        }

        errors = problems;
        return problems.Count == 0 ? found : [];
    }

    /// <summary>
    /// Visits a schema node; annotations are valid only on properties reached through <c>properties</c> keys alone.
    /// </summary>
    private static void Walk(JsonNode? node, List<string> path, bool reachable, List<McpParamHeader> found, List<string> problems)
    {
        if (node is not JsonObject schema) return;

        if (schema[Keyword] is { } annotation)
        {
            var at = path.Count == 0 ? "/" : "/" + string.Join('/', path);
            if (!reachable || path.Count == 0)
            {
                problems.Add($"x-mcp-header at {at} is not on a property reachable through 'properties' only");
            }
            else if (annotation is not JsonValue value || !value.TryGetValue<string>(out var name) || !TokenPattern().IsMatch(name))
            {
                problems.Add($"x-mcp-header at {at} must be a non-empty HTTP token");
            }
            else if (!IsPrimitive(schema))
            {
                problems.Add($"x-mcp-header '{name}' must annotate a string, integer or boolean parameter");
            }
            else
            {
                found.Add(new McpParamHeader(name, path.ToList()));
            }
        }

        if (schema["properties"] is JsonObject properties)
        {
            foreach (var (key, child) in properties)
            {
                Walk(child, [.. path, key], reachable, found, problems);
            }
        }

        foreach (var keyword in NonPropertyKeywords)
        {
            switch (schema[keyword])
            {
                case JsonObject child when keyword is "$defs" or "definitions" or "dependentSchemas" or "patternProperties":
                    foreach (var (_, nested) in child) Walk(nested, path, reachable: false, found, problems);
                    break;
                case JsonObject child:
                    Walk(child, path, reachable: false, found, problems);
                    break;
                case JsonArray array:
                    foreach (var nested in array) Walk(nested, path, reachable: false, found, problems);
                    break;
            }
        }
    }

    /// <summary>
    /// Whether the annotated schema is a single primitive type allowed in headers (<c>number</c> is excluded).
    /// </summary>
    private static bool IsPrimitive(JsonObject schema) =>
        schema["type"] is JsonValue type && type.TryGetValue<string>(out var name) && name is "string" or "integer" or "boolean";

    /// <summary>RFC 9110 token characters.</summary>
    [GeneratedRegex("^[!#$%&'*+.^_`|~0-9A-Za-z-]+$")]
    private static partial Regex TokenPattern();
}
