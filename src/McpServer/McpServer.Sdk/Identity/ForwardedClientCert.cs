using System.Text;

namespace McpServer.Sdk.Identity;

/// <summary>
/// Reads Envoy's <c>X-Forwarded-Client-Cert</c> header: elements separated by commas, fields by semicolons, and values
/// that may be double-quoted (with <c>\"</c> escapes) and so contain either separator. Splitting is quote-aware, so a
/// quoted value such as a certificate subject cannot smuggle a field into another element.
/// </summary>
public static class ForwardedClientCert
{
    /// <summary>
    /// Returns the <c>Hash</c> field of the last element (the hop that reached this pod).
    /// </summary>
    /// <param name="header">Header value.</param>
    /// <returns>The hash, or <c>null</c> when the header is empty, malformed or has no hash in its last element.</returns>
    public static string? LastHash(string? header)
    {
        if (string.IsNullOrEmpty(header) || Split(header, ',') is not { Count: > 0 } elements) return null;
        foreach (var field in Split(elements[^1], ';') ?? [])
        {
            var equals = field.IndexOf('=');
            if (equals > 0 && field[..equals].Trim().Equals("Hash", StringComparison.OrdinalIgnoreCase)) return Unquote(field[(equals + 1)..].Trim());
        }

        return null;
    }

    /// <summary>
    /// Splits on a separator outside double quotes, or returns <c>null</c> when a quote is left open.
    /// </summary>
    private static List<string>? Split(string value, char separator)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (quoted && c == '\\' && i + 1 < value.Length)
            {
                current.Append(c).Append(value[++i]);
                continue;
            }

            if (c == '"') quoted = !quoted;
            if (c == separator && !quoted)
            {
                parts.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(c);
        }

        if (quoted) return null;
        parts.Add(current.ToString());
        return parts;
    }

    /// <summary>
    /// Removes surrounding quotes and unescapes a value.
    /// </summary>
    private static string Unquote(string value) =>
        value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal) : value;
}
