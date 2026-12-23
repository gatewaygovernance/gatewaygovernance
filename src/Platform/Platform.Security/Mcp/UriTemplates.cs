using System.Text;
using System.Text.RegularExpressions;

namespace Platform.Security.Mcp;

/// <summary>
/// The URI template subset the platform governs: RFC 6570 simple expansion, <c>{name}</c> only, in the path. Each
/// variable matches one path segment, so an agent can only read URIs whose shape was reviewed at registration. A value
/// may hold only unreserved characters (<c>A-Z a-z 0-9 - . _ ~</c>) and percent-encodings, and values that could walk
/// out of that shape on the server are refused: <c>.</c> or <c>..</c> segments, and encoded slashes, backslashes,
/// dots, percent signs (double encoding) and control characters. Other RFC 6570 operators (<c>{+path}</c>,
/// <c>{/path}</c>, <c>{?query}</c>, …) and variables in the query string or fragment are rejected at registration, and
/// a template that is not supported never matches.
/// </summary>
public static partial class UriTemplates
{
    /// <summary>
    /// Checks that a template uses only supported expressions and has a scheme.
    /// </summary>
    /// <param name="template">URI template.</param>
    /// <param name="error">Why the template is refused.</param>
    /// <returns><c>true</c> when the template is supported.</returns>
    public static bool IsSupported(string template, out string? error)
    {
        error = null;
        var names = new HashSet<string>(StringComparer.Ordinal);
        var literal = new StringBuilder();
        var position = 0;
        var queryStart = template.IndexOfAny(['?', '#']);
        foreach (Match match in ExpressionPattern().Matches(template))
        {
            literal.Append(template, position, match.Index - position);
            position = match.Index + match.Length;
            if (!VariablePattern().IsMatch(match.Groups[1].Value)) error ??= $"expression '{match.Value}' is not a simple {{name}} variable";
            else if (!names.Add(match.Groups[1].Value)) error ??= $"variable '{match.Groups[1].Value}' is used more than once";
            if (queryStart >= 0 && match.Index > queryStart) error ??= $"variable '{match.Groups[1].Value}' is in the query string or fragment";
            if (position < template.Length && template[position] == '{') error ??= "adjacent variables are ambiguous";
        }

        literal.Append(template, position, template.Length - position);
        var text = literal.ToString();
        if (text.Contains('{') || text.Contains('}')) error ??= "unbalanced braces";
        if (names.Count == 0) error ??= "a template needs at least one variable (use a static URI otherwise)";
        if (!AbsoluteUris.IsAbsolute(ExpressionPattern().Replace(template, "x"))) error ??= "it does not expand to an absolute URI";
        return error is null;
    }

    /// <summary>
    /// Whether a URI is an expansion of a supported template with safe variable values.
    /// </summary>
    /// <param name="template">URI template.</param>
    /// <param name="uri">Requested URI.</param>
    /// <returns><c>true</c> on a safe match.</returns>
    public static bool Matches(string template, string uri)
    {
        if (!IsSupported(template, out _)) return false;

        var pattern = new StringBuilder(@"\A");
        var position = 0;
        foreach (Match match in ExpressionPattern().Matches(template))
        {
            pattern.Append(Regex.Escape(template[position..match.Index]));
            pattern.Append("([^/?#\\\\{}]+)");
            position = match.Index + match.Length;
        }

        pattern.Append(Regex.Escape(template[position..])).Append(@"\z");
        var result = Regex.Match(uri, pattern.ToString(), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
        return result.Success && result.Groups.Values.Skip(1).All(g => IsSafeValue(g.Value));
    }

    /// <summary>
    /// Whether a variable value is unreserved characters and safe percent-encodings that stay within its segment.
    /// </summary>
    private static bool IsSafeValue(string value) =>
        value is not ("." or "..")
        && ValuePattern().IsMatch(value)
        && PercentEncoding().Matches(value).All(m => IsSafeByte(Convert.ToByte(m.Groups[1].Value, 16)));

    /// <summary>
    /// Whether a percent-encoded byte is safe once the server decodes it.
    /// </summary>
    private static bool IsSafeByte(byte value) => value is >= 0x20 and not 0x7F and not (byte)'/' and not (byte)'\\' and not (byte)'.' and not (byte)'%';

    /// <summary>A template expression.</summary>
    [GeneratedRegex(@"\{([^{}]*)\}")]
    private static partial Regex ExpressionPattern();

    /// <summary>A simple variable name.</summary>
    [GeneratedRegex(@"\A[A-Za-z0-9_]+\z")]
    private static partial Regex VariablePattern();

    /// <summary>A variable value: unreserved characters and percent-encodings.</summary>
    [GeneratedRegex(@"\A(?:[A-Za-z0-9\-._~]|%[0-9A-Fa-f]{2})+\z", RegexOptions.CultureInvariant)]
    private static partial Regex ValuePattern();

    /// <summary>One percent-encoding.</summary>
    [GeneratedRegex("%([0-9A-Fa-f]{2})", RegexOptions.CultureInvariant)]
    private static partial Regex PercentEncoding();
}
