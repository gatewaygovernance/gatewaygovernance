namespace Gateway.Core.Protocol;

/// <summary>
/// The two eras of the MCP protocol: legacy revisions open a session with <c>initialize</c> (2025-11-25 and earlier);
/// modern revisions are stateless and carry version, client identity and capabilities on every request (2026-07-28 and
/// later, SEP-2575). The gateway serves both eras on the same endpoint.
/// </summary>
public static class ProtocolVersions
{
    /// <summary>The first modern (stateless) revision.</summary>
    public const string July2026 = "2026-07-28";

    /// <summary>
    /// Whether a revision is modern. Revisions are dates, so ordinal comparison orders them.
    /// </summary>
    /// <param name="version">Protocol version.</param>
    /// <returns><c>true</c> for 2026-07-28 and later.</returns>
    public static bool IsModern(string? version) => version is not null && string.CompareOrdinal(version, July2026) >= 0;

    /// <summary>
    /// The supported legacy revisions, newest first.
    /// </summary>
    /// <param name="supported">Configured supported revisions.</param>
    /// <returns>Legacy revisions.</returns>
    public static IReadOnlyList<string> Legacy(IEnumerable<string> supported) =>
        supported.Where(v => !IsModern(v)).OrderByDescending(v => v, StringComparer.Ordinal).ToList();

    /// <summary>
    /// The supported modern revisions, newest first.
    /// </summary>
    /// <param name="supported">Configured supported revisions.</param>
    /// <returns>Modern revisions.</returns>
    public static IReadOnlyList<string> Modern(IEnumerable<string> supported) =>
        supported.Where(IsModern).OrderByDescending(v => v, StringComparer.Ordinal).ToList();

    /// <summary>
    /// The newest revision both sides support within one era, if any.
    /// </summary>
    /// <param name="ours">Our supported revisions.</param>
    /// <param name="theirs">The peer's supported revisions.</param>
    /// <param name="modern">Which era to choose from.</param>
    /// <returns>The chosen revision, or <c>null</c>.</returns>
    public static string? Newest(IEnumerable<string> ours, IEnumerable<string> theirs, bool modern) =>
        ours.Intersect(theirs, StringComparer.Ordinal).Where(v => IsModern(v) == modern).OrderByDescending(v => v, StringComparer.Ordinal).FirstOrDefault();
}
