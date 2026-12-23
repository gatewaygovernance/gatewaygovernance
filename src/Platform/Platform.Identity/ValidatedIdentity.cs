using Platform.Identity.Assurance;

namespace Platform.Identity;

/// <summary>
/// Which party a token represents in the dual-token model.
/// </summary>
public enum TokenRole
{
    /// <summary>The agent (workload) identity, presented in <c>Authorization</c>.</summary>
    Actor,

    /// <summary>The human the agent acts for, presented in <c>X-Subject-Token</c>.</summary>
    Subject,
}

/// <summary>
/// How the gateway protects a validated token against replay across agents and requests.
/// </summary>
public enum ReplayProtection
{
    /// <summary>No gateway-side replay tracking (audience binding, short lifetimes and mTLS apply).</summary>
    None,

    /// <summary>The token id is bound to the first agent that presents it; any other agent presenting it is rejected.</summary>
    BindToActor,

    /// <summary>The token is accepted exactly once (e.g. a SAML assertion with a <c>OneTimeUse</c> condition).</summary>
    SingleUse,
}

/// <summary>
/// A token that passed validation by a trusted identity provider.
/// </summary>
/// <param name="ProviderId">Configured provider id that validated the token.</param>
/// <param name="Role">Role the token was validated for.</param>
/// <param name="Subject">Stable principal id (per-provider configured claim, e.g. <c>oid</c> or <c>sub</c>).</param>
/// <param name="Issuer">Token issuer.</param>
/// <param name="Claims">All claims (multi-valued claims as arrays).</param>
/// <param name="Expiry">Token expiry.</param>
/// <param name="Persona">Persona id (subject tokens), after the provider's claim and value mappings, if present.</param>
/// <param name="TokenId">Unique token id (<c>jti</c> or SAML assertion id), when the token carries one.</param>
/// <param name="Replay">Replay protection the gateway must apply to this token.</param>
/// <param name="Scopes">Scopes the token carries, as read by the provider's scope claims (<c>null</c> when not read).</param>
/// <param name="AuditFindings">Would-be denials of controls in audit mode (<c>{control}:{reason}</c>), recorded on the request.</param>
/// <param name="Assurance">Assurance levels the token proves (persona-assurance); <c>null</c> from a provider that does not read them, treated as the minimum.</param>
public sealed record ValidatedIdentity(
    string ProviderId,
    TokenRole Role,
    string Subject,
    string Issuer,
    IReadOnlyDictionary<string, object> Claims,
    DateTimeOffset Expiry,
    string? Persona,
    string? TokenId = null,
    ReplayProtection Replay = ReplayProtection.None,
    IReadOnlySet<string>? Scopes = null,
    IReadOnlyList<string>? AuditFindings = null,
    TokenAssurance? Assurance = null);
