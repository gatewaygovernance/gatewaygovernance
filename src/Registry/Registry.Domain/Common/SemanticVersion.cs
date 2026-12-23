using System.Globalization;
using System.Text.RegularExpressions;

namespace Registry.Domain.Common;

/// <summary>
/// A semantic version (MAJOR.MINOR.PATCH with an optional pre-release), ordered by SemVer 2.0 precedence on the
/// numeric parts and with any pre-release ranking below its release. Build metadata is ignored.
/// </summary>
/// <param name="Major">Major.</param>
/// <param name="Minor">Minor.</param>
/// <param name="Patch">Patch.</param>
/// <param name="PreRelease">Pre-release label, if any.</param>
public sealed partial record SemanticVersion(int Major, int Minor, int Patch, string? PreRelease) : IComparable<SemanticVersion>
{
    /// <summary>
    /// Parses a version.
    /// </summary>
    /// <param name="text">Text.</param>
    /// <param name="version">The version.</param>
    /// <returns><c>true</c> when it parsed.</returns>
    public static bool TryParse(string? text, out SemanticVersion version)
    {
        var match = text is null ? Match.Empty : Pattern().Match(text.Trim());
        version = match.Success
            ? new SemanticVersion(Number(match, 1), Number(match, 2), Number(match, 3), match.Groups[4].Success ? match.Groups[4].Value : null)
            : new SemanticVersion(0, 0, 0, null);
        return match.Success;
    }

    /// <summary>
    /// Parses a version, failing on invalid text.
    /// </summary>
    /// <param name="text">Text.</param>
    /// <returns>The version.</returns>
    /// <exception cref="FormatException">When the text is not a semantic version.</exception>
    public static SemanticVersion Parse(string text) =>
        TryParse(text, out var version) ? version : throw new FormatException($"'{text}' is not a semantic version.");

    /// <inheritdoc />
    public int CompareTo(SemanticVersion? other)
    {
        if (other is null) return 1;
        var numeric = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        if (numeric != 0) return numeric;
        return (PreRelease, other.PreRelease) switch
        {
            (null, null) => 0,
            (null, _) => 1,
            (_, null) => -1,
            _ => string.CompareOrdinal(PreRelease, other.PreRelease),
        };
    }

    /// <summary>
    /// Reads a numeric group.
    /// </summary>
    private static int Number(Match match, int group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    /// <summary>MAJOR.MINOR.PATCH[-pre][+build].</summary>
    [GeneratedRegex(@"^(\d{1,9})\.(\d{1,9})\.(\d{1,9})(?:-([0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$")]
    private static partial Regex Pattern();
}
