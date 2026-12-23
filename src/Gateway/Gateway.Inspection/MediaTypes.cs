using System.Text.RegularExpressions;

namespace Gateway.Inspection;

/// <summary>
/// The media types a server may declare on content it returns: a well-formed <c>type/subtype</c> with optional
/// <c>name=value</c> parameters, and which of them carry text the agent's model could read.
/// </summary>
public static partial class MediaTypes
{
    /// <summary>Longest media type kept.</summary>
    private const int MaxLength = 128;

    private static readonly string[] TextSubtypes = ["json", "xml", "yaml", "x-yaml", "javascript", "ecmascript", "csv", "x-www-form-urlencoded", "sql", "graphql", "x-sh", "markdown"];

    /// <summary>
    /// Whether a declared media type is well formed.
    /// </summary>
    /// <param name="mimeType">Declared media type.</param>
    /// <returns><c>true</c> when it may be relayed.</returns>
    public static bool IsValid(string? mimeType) => mimeType is { Length: > 0 and <= MaxLength } && Pattern().IsMatch(mimeType);

    /// <summary>
    /// Whether content of a media type is text: <c>text/*</c>, a structured-text type (JSON, XML, YAML, scripts, CSV,
    /// Markdown) or a <c>+json</c>/<c>+xml</c> suffix.
    /// </summary>
    /// <param name="mimeType">Declared media type.</param>
    /// <returns><c>true</c> for text.</returns>
    public static bool IsText(string? mimeType)
    {
        if (!IsValid(mimeType)) return false;
        var essence = mimeType!.Split(';')[0].Trim().ToLowerInvariant();
        var (type, subtype) = (essence[..essence.IndexOf('/')], essence[(essence.IndexOf('/') + 1)..]);
        return type == "text"
               || TextSubtypes.Contains(subtype)
               || subtype.EndsWith("+json", StringComparison.Ordinal)
               || subtype.EndsWith("+xml", StringComparison.Ordinal)
               || subtype.EndsWith("+yaml", StringComparison.Ordinal);
    }

    /// <summary>A media type with optional parameters.</summary>
    [GeneratedRegex(@"\A[A-Za-z0-9!#$&^_.+-]+/[A-Za-z0-9!#$&^_.+-]+(\s*;\s*[A-Za-z0-9!#$&^_.+-]+=[A-Za-z0-9!#$&^_.+-]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
