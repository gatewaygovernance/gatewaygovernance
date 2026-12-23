using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Platform.Security.Mcp;
using Platform.Policy;

namespace Gateway.Routing.Schemas;

/// <summary>
/// The <c>Mcp-Param-*</c> headers a tool declares (<c>x-mcp-header</c> in its pinned input schema), cached per manifest
/// hash. Used to check that a modern agent's headers match its arguments and to mirror arguments into headers when
/// calling modern backends.
/// </summary>
public sealed class ToolParamHeaders
{
    private readonly ConcurrentDictionary<string, IReadOnlyList<McpParamHeader>> _cache = new(StringComparer.Ordinal);

    /// <summary>
    /// The tool's mirrored parameters. Annotations are validated at registration; a tool whose annotations are invalid
    /// anyway mirrors nothing and its headers are refused.
    /// </summary>
    /// <param name="tool">Catalog tool.</param>
    /// <returns>Annotated parameters.</returns>
    public IReadOnlyList<McpParamHeader> For(CatalogToolDto tool) =>
        _cache.GetOrAdd(tool.ManifestHash, _ => McpParamHeaderAnnotations.Read(JsonNode.Parse(tool.InputSchema), out var _));

    /// <summary>
    /// Finds the first declared <c>Mcp-Param-*</c> header that is missing, malformed, unexpected or different from the
    /// arguments. Undeclared <c>Mcp-Param-*</c> headers are ignored, as the specification requires.
    /// </summary>
    /// <param name="tool">Catalog tool.</param>
    /// <param name="headers">Request headers.</param>
    /// <param name="arguments">Tool arguments.</param>
    /// <returns>The offending header name, or <c>null</c> when every header matches.</returns>
    public string? FindMismatch(CatalogToolDto tool, IHeaderDictionary headers, JsonNode? arguments)
    {
        var declared = For(tool);
        foreach (var header in declared)
        {
            var expected = header.ValueIn(arguments);
            var present = headers[header.HeaderName].ToString();
            if (expected is null)
            {
                if (present.Length > 0) return header.HeaderName;
                continue;
            }

            if (!McpHeaderValues.TryDecode(present, out var actual) || present.Length == 0 || !Same(expected, actual)) return header.HeaderName;
        }

        return null;
    }

    /// <summary>
    /// Compares a header value with the body value, numerically when both are numbers (<c>42.0</c> equals <c>42</c>).
    /// </summary>
    private static bool Same(string expected, string actual) =>
        expected == actual
        || (decimal.TryParse(expected, NumberStyles.Float, CultureInfo.InvariantCulture, out var a)
            && decimal.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out var b)
            && a == b);
}
