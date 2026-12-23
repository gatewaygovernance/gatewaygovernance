namespace Platform.Guardrail.Safety;

/// <summary>
/// A content-safety threshold for agents at or above a tier, optionally limited to one audience, persona or category
/// (GR-F03). A category's score at or above the threshold blocks.
/// </summary>
public sealed class SafetyThresholdRow
{
    /// <summary>Lowest risk tier the row applies to (1-4).</summary>
    public int Tier { get; set; } = 1;

    /// <summary>Persona audience (<c>internal</c> or <c>external</c>) the row is limited to; <c>null</c> for both.</summary>
    public string? Audience { get; set; }

    /// <summary>Persona id the row is limited to; <c>null</c> for every persona.</summary>
    public string? Persona { get; set; }

    /// <summary>Category the row is limited to; <c>null</c> for every category.</summary>
    public string? Category { get; set; }

    /// <summary>Threshold from 0 to 1; lower is stricter.</summary>
    public double Threshold { get; set; }
}

/// <summary>
/// The threshold table. Rows are cumulative and the lowest matching threshold applies, so a row can only make the
/// policy stricter for the calls it matches; a category no row matches is not enforced.
/// </summary>
/// <param name="rows">Rows.</param>
public sealed class SafetyThresholds(IReadOnlyList<SafetyThresholdRow> rows)
{
    /// <summary>Audience of the organisation's workforce.</summary>
    public const string Internal = "internal";

    /// <summary>Audience of customers, members, patients and partners.</summary>
    public const string External = "external";

    /// <summary>
    /// The shipped table: near-certain signals block everywhere, strong ones from tier 3, and external personas are held
    /// to a lower threshold at every tier (GR-03).
    /// </summary>
    public static IReadOnlyList<SafetyThresholdRow> Defaults { get; } =
    [
        new() { Tier = 1, Threshold = 0.9 },
        new() { Tier = 3, Threshold = 0.7 },
        new() { Tier = 1, Audience = External, Threshold = 0.5 },
        new() { Tier = 3, Audience = External, Threshold = 0.3 },
    ];

    /// <summary>The rows.</summary>
    public IReadOnlyList<SafetyThresholdRow> Rows { get; } = rows;

    /// <summary>
    /// Returns the threshold for a call.
    /// </summary>
    /// <param name="tier">Agent risk tier; <c>null</c> is treated as tier 4, the strictest.</param>
    /// <param name="audience">Persona audience.</param>
    /// <param name="persona">Persona id.</param>
    /// <param name="category">Category.</param>
    /// <returns>The threshold, or <c>null</c> when no row applies.</returns>
    public double? For(int? tier, string audience, string persona, string category)
    {
        var effectiveTier = tier ?? 4;
        var matching = Rows.Where(r => effectiveTier >= r.Tier
            && (r.Audience is null || r.Audience == audience)
            && (r.Persona is null || r.Persona == persona)
            && (r.Category is null || r.Category == category)).Select(r => r.Threshold).ToList();
        return matching.Count == 0 ? null : matching.Min();
    }

    /// <summary>
    /// Validates rows: tiers 1-4, thresholds 0-1, known audiences and categories.
    /// </summary>
    /// <param name="rows">Rows.</param>
    /// <param name="categories">Categories that can be scored.</param>
    /// <returns>Errors; empty when valid.</returns>
    public static IReadOnlyList<string> Validate(IEnumerable<SafetyThresholdRow> rows, IReadOnlyCollection<string> categories)
    {
        var errors = new List<string>();
        foreach (var (row, i) in rows.Select((r, i) => (r, i)))
        {
            if (row.Tier is < 1 or > 4) errors.Add($"thresholds[{i}]: tier {row.Tier} is not 1-4.");
            if (row.Threshold is < 0 or > 1) errors.Add($"thresholds[{i}]: threshold {row.Threshold} is not between 0 and 1.");
            if (row.Audience is not (null or Internal or External)) errors.Add($"thresholds[{i}]: audience '{row.Audience}' is not internal or external.");
            if (row.Category is { } category && !categories.Contains(category)) errors.Add($"thresholds[{i}]: category '{category}' is not one the guardrail scores.");
        }

        return errors;
    }
}
