using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Platform.Security.Mcp;

/// <summary>
/// Value encoding for MCP request headers that mirror body values (<c>Mcp-Name</c>, <c>Mcp-Param-{Name}</c>; MCP
/// 2026-07-28 Streamable HTTP, "Value Encoding"). Values that are not safe plain ASCII header values are carried as
/// <c>=?base64?{Base64(UTF-8)}?=</c>. Used by gateways both to validate agent requests and to build backend requests.
/// </summary>
public static class McpHeaderValues
{
    private const string Prefix = "=?base64?";
    private const string Suffix = "?=";

    /// <summary>
    /// Encodes a value for a header: plain when it is safe visible ASCII without leading or trailing whitespace and does
    /// not look like the sentinel, otherwise the Base64 sentinel form.
    /// </summary>
    /// <param name="value">Value.</param>
    /// <returns>Header value.</returns>
    public static string Encode(string value) =>
        IsPlainSafe(value) && !IsSentinel(value)
            ? value
            : Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)) + Suffix;

    /// <summary>
    /// Decodes a header value, rejecting invalid characters and malformed sentinels.
    /// </summary>
    /// <param name="header">Header value as received.</param>
    /// <param name="value">Decoded value.</param>
    /// <returns><c>true</c> when the value is well formed.</returns>
    public static bool TryDecode(string header, out string value)
    {
        value = string.Empty;
        if (!header.All(IsFieldChar)) return false;
        if (!IsSentinel(header))
        {
            value = header;
            return true;
        }

        try
        {
            value = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(Convert.FromBase64String(header[Prefix.Length..^Suffix.Length]));
            return true;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Converts a primitive JSON value to its header string form (strings as-is, integers in decimal, booleans
    /// lower-case).
    /// </summary>
    /// <param name="value">A string, integer or boolean value.</param>
    /// <returns>The string form, or <c>null</c> when the value is not a supported primitive.</returns>
    public static string? ToHeaderString(JsonNode? value)
    {
        if (value is not JsonValue primitive) return null;
        return primitive.GetValueKind() switch
        {
            JsonValueKind.String => primitive.GetValue<string>(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number when decimal.TryParse(primitive.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                                      && number == decimal.Truncate(number) => decimal.Truncate(number).ToString(CultureInfo.InvariantCulture),
            _ => null,
        };
    }

    /// <summary>
    /// Whether a value can travel as a plain header value: visible ASCII, space and tab only, no leading or trailing
    /// whitespace.
    /// </summary>
    private static bool IsPlainSafe(string value) =>
        value.Length > 0
        && value.All(c => c is '\t' or (>= ' ' and <= '~'))
        && !char.IsWhiteSpace(value[0])
        && !char.IsWhiteSpace(value[^1]);

    /// <summary>
    /// Whether a value has the sentinel shape.
    /// </summary>
    private static bool IsSentinel(string value) =>
        value.Length >= Prefix.Length + Suffix.Length && value.StartsWith(Prefix, StringComparison.Ordinal) && value.EndsWith(Suffix, StringComparison.Ordinal);

    /// <summary>
    /// Characters allowed in a received field value (RFC 9110: visible ASCII, space, tab).
    /// </summary>
    private static bool IsFieldChar(char c) => c is '\t' or (>= ' ' and <= '~');
}
