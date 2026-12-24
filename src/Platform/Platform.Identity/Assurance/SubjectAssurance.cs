using Platform.Policy;

namespace Platform.Identity.Assurance;

/// <summary>
/// persona-assurance: the person an agent acts for must have authenticated, through the persona's own identity provider, at or
/// above the persona's minimum levels. Both gateways apply it the same way; each turns a shortfall into its own error.
/// </summary>
public static class SubjectAssurance
{
    /// <summary>
    /// Compares the subject token with what the policy says its persona requires. A call without a subject, or for a
    /// persona the policy lists no requirement for (a policy file, or no grant to it), has nothing to check.
    /// </summary>
    /// <param name="policy">The agent's effective policy.</param>
    /// <param name="subject">Validated subject token, if any.</param>
    /// <returns>The shortfall, or <c>null</c>.</returns>
    public static AssuranceShortfall? Check(EffectivePolicyDto policy, ValidatedIdentity? subject)
    {
        if (subject?.Persona is not { } persona) return null;
        var required = policy.Personas?.FirstOrDefault(p => p.Id == persona);
        return required is null ? null : Check(subject, persona, required.IdentityProvider, required.MinimumAal, required.MinimumIal);
    }

    /// <summary>
    /// Compares a validated subject token with a persona's requirements.
    /// </summary>
    /// <param name="subject">Validated subject token.</param>
    /// <param name="persona">Persona id, for the message.</param>
    /// <param name="identityProvider">Provider the persona's tokens must come from, or <c>null</c> for any trusted one.</param>
    /// <param name="minimumAal">Lowest authenticator assurance level accepted.</param>
    /// <param name="minimumIal">Lowest identity assurance level accepted, or <c>null</c> for no requirement.</param>
    /// <returns>The shortfall, or <c>null</c> when the token meets every requirement.</returns>
    public static AssuranceShortfall? Check(ValidatedIdentity subject, string persona, string? identityProvider, int minimumAal, int? minimumIal)
    {
        if (identityProvider is not null && !string.Equals(identityProvider, subject.ProviderId, StringComparison.Ordinal))
        {
            return new AssuranceShortfall(IdentityReasons.PersonaProviderMismatch, $"Persona '{persona}' is accepted only from identity provider '{identityProvider}'.");
        }

        var proven = subject.Assurance ?? TokenAssurance.Minimum;
        if (proven.Aal < minimumAal)
        {
            return new AssuranceShortfall(IdentityReasons.AssuranceInsufficient, $"Persona '{persona}' requires AAL{minimumAal}; the subject authenticated at AAL{proven.Aal}.");
        }

        return minimumIal is { } ial && proven.Ial < ial
            ? new AssuranceShortfall(IdentityReasons.AssuranceInsufficient, $"Persona '{persona}' requires IAL{ial}; the subject token proves IAL{proven.Ial}.")
            : null;
    }
}

/// <summary>
/// Why a subject token falls short of its persona's requirements.
/// </summary>
/// <param name="Reason"><see cref="IdentityReasons.AssuranceInsufficient"/> or <see cref="IdentityReasons.PersonaProviderMismatch"/>.</param>
/// <param name="Message">Human-readable message (never contains claim values).</param>
public sealed record AssuranceShortfall(string Reason, string Message);
