using Platform.Security.Authentication;

namespace Platform.Identity.Assurance;

/// <summary>
/// How one identity provider's subject tokens prove NIST SP 800-63 assurance (persona-assurance, ADR-0012 decision 1). A token
/// earns the highest level any of its <c>acr</c> or <c>amr</c> values maps to, and AAL1 and IAL1 when none maps, so a
/// provider that is not configured never over-states assurance. AAL3 and any IAL above 1 must be mapped explicitly.
/// Values are lists rather than maps because <c>acr</c> values are usually URIs, which configuration keys cannot hold.
/// </summary>
public sealed class AssuranceOptions
{
    /// <summary>Claim carrying the authentication context class (OIDC <c>acr</c>, or a SAML authentication context claim).</summary>
    public string AcrClaim { get; set; } = "acr";

    /// <summary>Claim carrying the authentication methods (RFC 8176 <c>amr</c>).</summary>
    public string AmrClaim { get; set; } = AuthenticationMethods.Claim;

    /// <summary><c>acr</c> values and the levels they prove, e.g. <c>http://idmanagement.gov/ns/assurance/ial/2</c>.</summary>
    public List<AssuranceValue> AcrValues { get; set; } = [];

    /// <summary><c>amr</c> values and the AAL they prove. Empty means <see cref="DefaultAmrValues"/>.</summary>
    public List<AssuranceValue> AmrValues { get; set; } = [];

    /// <summary>Optional claim carrying the identity assurance level as a number from 1 to 3.</summary>
    public string? IalClaim { get; set; }

    /// <summary>The MFA methods every admin plane accepts, each proving AAL2.</summary>
    public static IReadOnlyList<AssuranceValue> DefaultAmrValues { get; } =
        AuthenticationMethods.DefaultMfaMethods.Select(m => new AssuranceValue { Value = m, Aal = 2 }).ToList();

    /// <summary>The <c>amr</c> values in effect.</summary>
    public IReadOnlyList<AssuranceValue> EffectiveAmrValues => AmrValues.Count > 0 ? AmrValues : DefaultAmrValues;

    /// <summary>
    /// Ensures every mapping names a value and levels from 1 to 3.
    /// </summary>
    /// <param name="providerId">Provider id, for the message.</param>
    /// <exception cref="InvalidOperationException">On a blank value or a level out of range.</exception>
    public void Validate(string providerId)
    {
        foreach (var value in AcrValues.Concat(AmrValues))
        {
            if (string.IsNullOrWhiteSpace(value.Value)) throw new InvalidOperationException($"Identity provider '{providerId}' has an assurance mapping without a value.");
            if (value.Aal is < 1 or > 3 || value.Ial is < 1 or > 3)
            {
                throw new InvalidOperationException($"Identity provider '{providerId}' maps '{value.Value}' to an assurance level outside 1-3.");
            }
        }
    }
}

/// <summary>
/// One claim value and the assurance levels it proves.
/// </summary>
public sealed class AssuranceValue
{
    /// <summary>Claim value, compared case-insensitively.</summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>Authenticator assurance level proven, if any.</summary>
    public int? Aal { get; set; }

    /// <summary>Identity assurance level proven, if any.</summary>
    public int? Ial { get; set; }
}
