using Registry.Domain.Compliance;

namespace Registry.Domain.Personas;

/// <summary>
/// What a persona requires of the subject token at the gateways (persona-assurance, ADR-0012 decision 1): the persona's own AAL,
/// raised to the requirement for each regulated category its grants reach. A category without a profile requirement
/// needs AAL2, the NIST SP 800-63 level for access to personal data. An IAL is required only of external personas that
/// reach regulated data, since the workforce is proofed by the organisation, not per token.
/// </summary>
/// <param name="MinimumAal">Lowest authenticator assurance level accepted.</param>
/// <param name="MinimumIal">Lowest identity assurance level accepted, or <c>null</c> for no requirement.</param>
public sealed record PersonaRequirements(int MinimumAal, int? MinimumIal)
{
    /// <summary>What a regulated category requires when no profile sets a requirement for it.</summary>
    public static AssuranceLevels RegulatedDefault { get; } = new(1, 2, 1);

    /// <summary>
    /// Derives the requirements for a persona from the data classes its grants reach.
    /// </summary>
    /// <param name="persona">Persona record.</param>
    /// <param name="dataClasses">Data classes of the persona's grants in force.</param>
    /// <param name="compliance">Composed compliance rules.</param>
    /// <returns>The requirements.</returns>
    public static PersonaRequirements For(Persona persona, IEnumerable<string> dataClasses, ComplianceContext compliance)
    {
        var required = dataClasses
            .Select(c => compliance.DataClasses.TryGetValue(c, out var dataClass) ? dataClass.Category : null)
            .OfType<string>()
            .Where(compliance.IsRegulated)
            .Distinct(StringComparer.Ordinal)
            .Select(category => compliance.AssuranceRequirements.GetValueOrDefault(category) ?? RegulatedDefault)
            .ToList();
        var aal = required.Select(r => r.Aal).Append(persona.Assurance?.Aal ?? 1).Max();
        int? ial = persona.Audience == PersonaAudience.External && required.Count > 0
            ? required.Select(r => r.Ial).Append(persona.Assurance?.Ial ?? 1).Max()
            : null;
        return new PersonaRequirements(aal, ial);
    }
}
