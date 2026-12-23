using Platform.Controls.Catalog;

namespace Platform.Controls.Loading;

/// <summary>
/// Accepts the control ids used before ADR-0029 for one release: each is replaced by its current key, with a warning.
/// </summary>
internal static class FormerControlIds
{
    /// <summary>
    /// Returns a controls document that uses current keys only.
    /// </summary>
    /// <param name="document">The document as written.</param>
    /// <param name="errors">Receives a control given under two ids.</param>
    /// <param name="warnings">Receives each former id used.</param>
    /// <returns>The document with current keys.</returns>
    public static ControlsDocument Replace(ControlsDocument document, List<string> errors, List<string> warnings) => new()
    {
        Component = document.Component,
        Profiles = document.Profiles,
        Controls = Replace(document.Controls, "controls", errors, warnings),
        Overrides = document.Overrides.ToDictionary(
            kind => kind.Key,
            kind => kind.Value.ToDictionary(
                target => target.Key,
                target => Replace(target.Value, $"overrides.{kind.Key}.{target.Key}", errors, warnings),
                StringComparer.Ordinal),
            StringComparer.Ordinal),
    };

    /// <summary>
    /// Returns the current key for an id, warning when it is a former one.
    /// </summary>
    /// <param name="id">Id as written.</param>
    /// <param name="location">Where it was written, for the warning.</param>
    /// <param name="warnings">Receives the warning.</param>
    /// <returns>The current key.</returns>
    public static string Replace(string id, string location, List<string> warnings)
    {
        var key = ControlCatalog.Canonical(id);
        if (key != id) warnings.Add($"{location}: control id '{id}' is deprecated; use '{key}'.");
        return key;
    }

    /// <summary>
    /// Replaces the keys of one section. Two ids for the same control are an error, because one would be ignored.
    /// </summary>
    private static Dictionary<string, T> Replace<T>(Dictionary<string, T> entries, string location, List<string> errors, List<string> warnings)
    {
        var result = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var (id, entry) in entries)
        {
            var key = Replace(id, location, warnings);
            if (!result.TryAdd(key, entry)) errors.Add($"{location}.{key}: the control is listed more than once, under its key and a former id.");
        }

        return result;
    }
}
