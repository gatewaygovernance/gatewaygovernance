using System.Text.RegularExpressions;

namespace Platform.Security.Mcp;

/// <summary>
/// Absolute URI checks that behave the same on every OS. <see cref="Uri.TryCreate(string, UriKind, out Uri)"/> with
/// <see cref="UriKind.Absolute"/> accepts a rooted path such as <c>/relative/x</c> on Linux and macOS, reading it as an
/// implicit <c>file://</c> URI; a URI here must instead name its scheme explicitly (RFC 3986 section 3.1).
/// </summary>
public static partial class AbsoluteUris
{
    /// <summary>
    /// Parses text as an absolute URI with an explicit scheme.
    /// </summary>
    /// <param name="text">Text to parse.</param>
    /// <param name="uri">The URI, when valid.</param>
    /// <returns><c>true</c> when the text starts with a scheme and parses as an absolute URI.</returns>
    public static bool TryParse(string? text, out Uri? uri)
    {
        uri = null;
        return text is not null && SchemePattern().IsMatch(text) && Uri.TryCreate(text, UriKind.Absolute, out uri);
    }

    /// <summary>
    /// Returns whether text is an absolute URI with an explicit scheme.
    /// </summary>
    /// <param name="text">Text to check.</param>
    /// <returns><c>true</c> when valid.</returns>
    public static bool IsAbsolute(string? text) => TryParse(text, out _);

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9+.-]*:")]
    private static partial Regex SchemePattern();
}
