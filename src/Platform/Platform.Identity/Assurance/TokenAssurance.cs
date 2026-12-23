using System.Globalization;

namespace Platform.Identity.Assurance;

/// <summary>
/// The NIST SP 800-63 levels a validated token proves (persona-assurance): read once at validation from the provider's
/// <see cref="AssuranceOptions"/>.
/// </summary>
/// <param name="Aal">Authenticator assurance level, 1-3.</param>
/// <param name="Ial">Identity assurance level, 1-3.</param>
public sealed record TokenAssurance(int Aal, int Ial)
{
    /// <summary>What a token proves without any mapped evidence.</summary>
    public static TokenAssurance Minimum { get; } = new(1, 1);

    /// <summary>
    /// Reads the levels a token's claims prove.
    /// </summary>
    /// <param name="claims">Flattened claims (multi-valued claims as arrays).</param>
    /// <param name="options">The provider's assurance mappings.</param>
    /// <returns>The highest levels any claim value maps to, at least <see cref="Minimum"/>.</returns>
    public static TokenAssurance Read(IReadOnlyDictionary<string, object> claims, AssuranceOptions options)
    {
        var matched = Matches(claims, options.AcrClaim, options.AcrValues).Concat(Matches(claims, options.AmrClaim, options.EffectiveAmrValues)).ToList();
        var ial = options.IalClaim is { } ialClaim
            ? Values(claims, ialClaim).Select(v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var level) && level is >= 1 and <= 3 ? level : 1).DefaultIfEmpty(1).Max()
            : 1;
        return new TokenAssurance(
            matched.Select(m => m.Aal ?? 1).Append(Minimum.Aal).Max(),
            matched.Select(m => m.Ial ?? 1).Append(ial).Max());
    }

    /// <summary>
    /// Returns the mappings whose value the claim carries.
    /// </summary>
    private static IEnumerable<AssuranceValue> Matches(IReadOnlyDictionary<string, object> claims, string claim, IReadOnlyList<AssuranceValue> mappings)
    {
        var values = Values(claims, claim).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return mappings.Where(m => values.Contains(m.Value));
    }

    /// <summary>
    /// Returns a claim's values, whether single or multi-valued.
    /// </summary>
    private static IEnumerable<string> Values(IReadOnlyDictionary<string, object> claims, string claim) =>
        claims.GetValueOrDefault(claim) switch
        {
            string single => [single],
            string[] many => many,
            _ => [],
        };
}
