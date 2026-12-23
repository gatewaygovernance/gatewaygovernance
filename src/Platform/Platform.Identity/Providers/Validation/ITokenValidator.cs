using System.Security.Claims;

namespace Platform.Identity.Providers.Validation;

/// <summary>
/// A token whose signature, issuer, audience and lifetime have been verified, before claim mapping.
/// </summary>
/// <param name="Identity">Claims from the token.</param>
/// <param name="Issuer">Validated issuer.</param>
/// <param name="Expiry">Expiry.</param>
/// <param name="TokenId">Token id (<c>jti</c> or assertion id), if any.</param>
/// <param name="OneTimeUse">Whether the token itself demands single use (SAML <c>OneTimeUse</c>).</param>
public sealed record ValidatedToken(ClaimsIdentity Identity, string Issuer, DateTimeOffset Expiry, string? TokenId, bool OneTimeUse);

/// <summary>
/// Cryptographic validation of one token format against one issuer's metadata. Providers compose validators (ADFS
/// accepts both JWT and SAML) and share claim mapping.
/// </summary>
public interface ITokenValidator
{
    /// <summary>Format this validator accepts.</summary>
    TokenFormat Format { get; }

    /// <summary>Claim holding the principal id when the configuration does not map one.</summary>
    string DefaultPrincipalClaim { get; }

    /// <summary>Replay protection applied when the configuration does not choose one.</summary>
    ReplayProtection DefaultReplay { get; }

    /// <summary>
    /// Validates a token.
    /// </summary>
    /// <param name="token">Raw token.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The validated token.</returns>
    /// <exception cref="IdentityRejection">401 when invalid; 503 when metadata is unavailable or stale.</exception>
    Task<ValidatedToken> ValidateAsync(string token, CancellationToken cancellationToken);

    /// <summary>
    /// Reports metadata health.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Health.</returns>
    Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken);
}
