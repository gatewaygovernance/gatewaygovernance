namespace Registry.Domain.Common;

/// <summary>
/// Helpers for the normalized string sets (categories, roles, identifiers) used throughout the domain.
/// </summary>
public static class TextSets
{
    /// <summary>
    /// Trims, removes blanks and duplicates (ordinal), and sorts the values so sets compare deterministically.
    /// </summary>
    /// <param name="values">Raw values, possibly null.</param>
    /// <returns>A sorted, distinct list.</returns>
    public static List<string> Normalize(IEnumerable<string>? values) =>
        (values ?? [])
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Compares two sequences element-by-element, treating <c>null</c> as empty.
    /// </summary>
    /// <typeparam name="T">Element type with value equality.</typeparam>
    /// <param name="left">First sequence.</param>
    /// <param name="right">Second sequence.</param>
    /// <returns><c>true</c> when both sequences contain equal elements in the same order.</returns>
    public static bool SameSequence<T>(IEnumerable<T>? left, IEnumerable<T>? right) =>
        (left ?? []).SequenceEqual(right ?? []);
}
