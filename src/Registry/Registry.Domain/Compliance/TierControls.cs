using System.Text.RegularExpressions;

namespace Registry.Domain.Compliance;

/// <summary>
/// What a risk tier requires of the gateways beyond control floors (ADR-0012 decision 6).
/// </summary>
/// <param name="RequireHumanApprovalForWrites">Whether every call to a writing tool needs the person's approval.</param>
/// <param name="MaxSessionMinutes">Longest session, or <c>null</c> for no limit.</param>
public sealed record TierRequirements(bool RequireHumanApprovalForWrites, int? MaxSessionMinutes)
{
    /// <summary>No requirement.</summary>
    public static TierRequirements None { get; } = new(false, null);
}

/// <summary>
/// The control floors a risk tier requires (ADR-0012 decision 6): the lowest mode each named control may run at for
/// an agent of that tier. The registry sends them in the agent's effective policy (<c>ControlFloors</c>, ADR-0011),
/// where they raise the gateway's modes and outrank shadow periods.
/// </summary>
/// <param name="Tier">Risk tier (1-4).</param>
/// <param name="Floors">Control id to lowest mode (<c>audit</c> or <c>enforce</c>).</param>
/// <param name="RequireHumanApprovalForWrites">Whether every call to a writing tool needs the person's approval (GV-G07-G10).</param>
/// <param name="MaxSessionMinutes">Longest an MCP session, or the person's authentication, may last for the agent; <c>null</c> for no limit.</param>
public sealed partial record TierControls(int Tier, IReadOnlyDictionary<string, string> Floors, bool RequireHumanApprovalForWrites = false, int? MaxSessionMinutes = null)
{
    /// <summary>Shortest session limit a profile may set.</summary>
    public const int MinSessionMinutes = 5;

    /// <summary>Longest session limit a profile may set (one day).</summary>
    public const int MaxSessionLimitMinutes = 1440;

    /// <summary>Mode names in increasing strictness; a floor is one of the last two.</summary>
    private static readonly string[] Modes = ["off", "audit", "enforce"];

    /// <summary>
    /// Returns a mode's rank, or -1 when it is not a mode.
    /// </summary>
    /// <param name="mode">Mode name.</param>
    /// <returns>0 for off, 1 for audit, 2 for enforce.</returns>
    public static int Rank(string mode) => Array.IndexOf(Modes, mode);

    /// <summary>
    /// Returns the stricter of two modes.
    /// </summary>
    /// <param name="a">A mode.</param>
    /// <param name="b">Another mode.</param>
    /// <returns>The stricter one.</returns>
    public static string Stricter(string a, string b) => Rank(a) >= Rank(b) ? a : b;

    /// <summary>
    /// Validates one profile's tier controls: tiers 1-4, each once, floors on well-formed control ids at audit or
    /// enforce, and no tier looser than a lower tier for any control that tier names.
    /// </summary>
    /// <param name="tiers">The profile's tier controls.</param>
    /// <param name="errors">Receives problems.</param>
    public static void Validate(IReadOnlyList<TierControls> tiers, List<string> errors)
    {
        foreach (var duplicate in tiers.GroupBy(t => t.Tier).Where(g => g.Count() > 1)) errors.Add($"Tier {duplicate.Key} has tier controls more than once.");
        foreach (var tier in tiers)
        {
            if (tier.Tier is < 1 or > 4) errors.Add($"Tier controls name tier {tier.Tier}; tiers are 1-4.");
            if (tier.MaxSessionMinutes is < MinSessionMinutes or > MaxSessionLimitMinutes)
            {
                errors.Add($"Tier {tier.Tier} maxSessionMinutes is {tier.MaxSessionMinutes}; it must be {MinSessionMinutes}-{MaxSessionLimitMinutes}.");
            }

            foreach (var (control, mode) in tier.Floors)
            {
                if (!ControlIdPattern().IsMatch(control)) errors.Add($"Tier {tier.Tier} floor names '{control}', which is not a control id.");
                if (Rank(mode) < 1) errors.Add($"Tier {tier.Tier} floor for {control} is '{mode}'; a floor is audit or enforce.");
            }
        }

        var ordered = tiers.OrderBy(t => t.Tier).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            for (var j = i + 1; j < ordered.Count; j++)
            {
                if (ordered[i].RequireHumanApprovalForWrites && !ordered[j].RequireHumanApprovalForWrites)
                {
                    errors.Add($"Tier {ordered[j].Tier} drops requireHumanApprovalForWrites that tier {ordered[i].Tier} sets; a higher tier may only add requirements.");
                }

                if (ordered[i].MaxSessionMinutes is { } lower && (ordered[j].MaxSessionMinutes ?? int.MaxValue) > lower)
                {
                    errors.Add($"Tier {ordered[j].Tier} allows longer sessions than tier {ordered[i].Tier} ({lower} minutes); a higher tier may only shorten them.");
                }

                foreach (var (control, mode) in ordered[i].Floors)
                {
                    var higher = ordered[j].Floors.GetValueOrDefault(control, "off");
                    if (Rank(higher) < Rank(mode))
                    {
                        errors.Add($"Tier {ordered[j].Tier} is looser than tier {ordered[i].Tier} for {control} ({higher} < {mode}); a higher tier may only add or raise floors.");
                    }
                }
            }
        }
    }

    /// <summary>
    /// Composes the profiles' tier controls: for each tier, the strictest floor any profile sets at that tier or any
    /// lower tier, so the composed result is monotonic even when profiles cover different tiers.
    /// </summary>
    /// <param name="tiers">Every profile's tier controls.</param>
    /// <returns>Floors for tiers 1-4.</returns>
    public static IReadOnlyDictionary<int, IReadOnlyDictionary<string, string>> Compose(IEnumerable<TierControls> tiers)
    {
        var all = tiers.ToList();
        var result = new Dictionary<int, IReadOnlyDictionary<string, string>>();
        for (var tier = 1; tier <= 4; tier++)
        {
            result[tier] = all.Where(t => t.Tier <= tier)
                .SelectMany(t => t.Floors)
                .GroupBy(f => f.Key, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Select(f => f.Value).Aggregate(Stricter), StringComparer.Ordinal);
        }

        return result;
    }

    /// <summary>
    /// Composes the profiles' per-tier requirements like the floors: at each tier, approval is required if any profile
    /// requires it at that tier or a lower one, and the session limit is the shortest any of them sets.
    /// </summary>
    /// <param name="tiers">Every profile's tier controls.</param>
    /// <returns>Requirements for tiers 1-4.</returns>
    public static IReadOnlyDictionary<int, TierRequirements> ComposeRequirements(IEnumerable<TierControls> tiers)
    {
        var all = tiers.ToList();
        var result = new Dictionary<int, TierRequirements>();
        for (var tier = 1; tier <= 4; tier++)
        {
            var applicable = all.Where(t => t.Tier <= tier).ToList();
            result[tier] = new TierRequirements(
                applicable.Any(t => t.RequireHumanApprovalForWrites),
                applicable.Select(t => t.MaxSessionMinutes).OfType<int>().Cast<int?>().Min());
        }

        return result;
    }

    [GeneratedRegex("^[A-Z]{2,3}-[A-Z0-9]{1,4}$")]
    private static partial Regex ControlIdPattern();
}
