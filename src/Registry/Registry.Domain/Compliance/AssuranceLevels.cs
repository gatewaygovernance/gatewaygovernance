using Registry.Domain.Common;

namespace Registry.Domain.Compliance;

/// <summary>
/// NIST SP 800-63 assurance levels, each 1–3: identity proofing (IAL), authenticator (AAL) and federation (FAL).
/// </summary>
/// <param name="Ial">Identity assurance level.</param>
/// <param name="Aal">Authenticator assurance level.</param>
/// <param name="Fal">Federation assurance level.</param>
public sealed record AssuranceLevels(int Ial, int Aal, int Fal)
{
    /// <summary>
    /// Returns whether these levels meet a requirement on every axis.
    /// </summary>
    /// <param name="required">Required levels.</param>
    /// <returns><c>true</c> when each level is at least the required one.</returns>
    public bool Meets(AssuranceLevels required) => Ial >= required.Ial && Aal >= required.Aal && Fal >= required.Fal;

    /// <summary>
    /// Returns the levels after checking each is 1–3.
    /// </summary>
    /// <returns>These levels.</returns>
    /// <exception cref="DomainRuleException">When a level is out of range.</exception>
    public AssuranceLevels Validated() =>
        new(Guard.InRange(Ial, 1, 3, "ial"), Guard.InRange(Aal, 1, 3, "aal"), Guard.InRange(Fal, 1, 3, "fal"));
}
