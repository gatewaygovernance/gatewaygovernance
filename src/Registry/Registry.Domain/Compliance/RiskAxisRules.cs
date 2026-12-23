namespace Registry.Domain.Compliance;

/// <summary>
/// How each of the five risk axes is scored from 1 to 4 (GV-G11, ADR-0012 decision 4). A profile can set any value;
/// several profiles compose to the highest score per value, and anything unset keeps the platform default.
/// </summary>
/// <param name="Persona">Score by persona audience (<c>internal</c>, <c>external</c>).</param>
/// <param name="Data">Score by data class sensitivity (<c>public</c>, <c>internal</c>, <c>confidential</c>, <c>restricted</c>), and <c>regulated</c> for any regulated category.</param>
/// <param name="Action">Score by the strongest action (<c>read</c>, <c>write</c>, <c>irreversible</c>).</param>
/// <param name="OutputImpact">Score by where output lands (<c>none</c>, <c>person</c>, <c>systemOfRecord</c>, <c>externalParty</c>).</param>
/// <param name="Channel">Score by who can invoke the agent (<c>internal</c>, <c>partner</c>, <c>public</c>).</param>
public sealed record RiskAxisRules(
    IReadOnlyDictionary<string, int> Persona,
    IReadOnlyDictionary<string, int> Data,
    IReadOnlyDictionary<string, int> Action,
    IReadOnlyDictionary<string, int> OutputImpact,
    IReadOnlyDictionary<string, int> Channel)
{
    /// <summary>Data key scored for any regulated category.</summary>
    public const string Regulated = "regulated";

    /// <summary>Platform defaults, used for any value a profile does not set.</summary>
    public static RiskAxisRules Default { get; } = new(
        Map(("internal", 1), ("external", 3)),
        Map(("public", 1), ("internal", 1), ("confidential", 2), ("restricted", 3), (Regulated, 4)),
        Map(("read", 1), ("write", 3), ("irreversible", 4)),
        Map(("none", 1), ("person", 2), ("systemOfRecord", 3), ("externalParty", 4)),
        Map(("internal", 1), ("partner", 3), ("public", 4)));

    /// <summary>
    /// Composes rules strictest-wins: the highest score per value, over the platform defaults.
    /// </summary>
    /// <param name="rules">Profile rules (partial).</param>
    /// <returns>The composed rules.</returns>
    public static RiskAxisRules Compose(IEnumerable<RiskAxisRules> rules)
    {
        var all = rules.Prepend(Default).ToList();
        return new RiskAxisRules(
            Merge(all.Select(r => r.Persona)),
            Merge(all.Select(r => r.Data)),
            Merge(all.Select(r => r.Action)),
            Merge(all.Select(r => r.OutputImpact)),
            Merge(all.Select(r => r.Channel)));
    }

    /// <summary>
    /// Returns a value's score on an axis.
    /// </summary>
    /// <param name="axis">The axis rules.</param>
    /// <param name="value">Value.</param>
    /// <param name="field">Field name for errors.</param>
    /// <returns>The score.</returns>
    /// <exception cref="Common.DomainRuleException">When the value is not defined for the axis.</exception>
    public static int Score(IReadOnlyDictionary<string, int> axis, string value, string field) =>
        axis.TryGetValue(value, out var score)
            ? score
            : throw new Common.DomainRuleException($"risk.{field}_unknown", $"'{value}' is not a {field} value ({string.Join(", ", axis.Keys)}).");

    /// <summary>
    /// Merges axis maps, keeping the highest score per value (comparison ignores case).
    /// </summary>
    private static Dictionary<string, int> Merge(IEnumerable<IReadOnlyDictionary<string, int>> maps) =>
        maps.SelectMany(m => m).GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Max(p => p.Value), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Builds a case-insensitive map.
    /// </summary>
    private static Dictionary<string, int> Map(params (string Key, int Score)[] entries) =>
        entries.ToDictionary(e => e.Key, e => e.Score, StringComparer.OrdinalIgnoreCase);
}
