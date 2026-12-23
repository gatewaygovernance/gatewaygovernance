namespace Platform.Identity;

/// <summary>
/// Validation inputs for one token.
/// </summary>
/// <param name="Role">Whether the token is presented as actor or subject.</param>
/// <param name="ExpectedEnvironment">Gateway environment, for providers that bind tokens to environments.</param>
/// <param name="Format">Detected token format.</param>
public sealed record TokenValidationContext(TokenRole Role, string? ExpectedEnvironment, TokenFormat Format = TokenFormat.Jwt);

/// <summary>
/// Health of an identity provider (metadata/JWKS reachability).
/// </summary>
/// <param name="ProviderId">Provider id.</param>
/// <param name="Healthy">Whether the provider can currently validate tokens.</param>
/// <param name="Detail">Short detail for operators (no secrets).</param>
public sealed record ProviderHealth(string ProviderId, bool Healthy, string Detail);

/// <summary>
/// A trusted token issuer. Implementations are pluggable (Entra, Keycloak, generic OIDC, ADFS,
/// SAML, or custom assemblies); the policy model is not. Implementations must fail closed: any doubt is a rejection.
/// </summary>
public interface IIdentityProvider
{
    /// <summary>
    /// Configured provider id, e.g. <c>entra-corporate</c>.
    /// </summary>
    string ProviderId { get; }

    /// <summary>
    /// Issuers this provider validates (published as authorization servers in protected-resource metadata).
    /// </summary>
    IReadOnlyList<string> Issuers { get; }

    /// <summary>
    /// Roles this provider is trusted for (a provider trusted only for subjects cannot vouch for agents).
    /// </summary>
    IReadOnlySet<TokenRole> Roles { get; }

    /// <summary>
    /// Token formats this provider validates (JWT unless the provider says otherwise).
    /// </summary>
    IReadOnlySet<TokenFormat> Formats => JwtOnly;

    /// <summary>The default format set.</summary>
    private static readonly IReadOnlySet<TokenFormat> JwtOnly = new HashSet<TokenFormat> { TokenFormat.Jwt };

    /// <summary>
    /// Returns whether this provider issues tokens with the given issuer.
    /// </summary>
    /// <param name="issuer">Unvalidated <c>iss</c> value read from the token.</param>
    /// <returns><c>true</c> when the issuer belongs to this provider.</returns>
    bool CanHandle(string issuer);

    /// <summary>
    /// Fully validates a token (signature, issuer, audience, lifetime, algorithm).
    /// </summary>
    /// <param name="token">Raw token.</param>
    /// <param name="context">Validation context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The validated identity.</returns>
    /// <exception cref="IdentityRejection">When the token is invalid (401) or the provider is unavailable (503).</exception>
    Task<ValidatedIdentity> ValidateTokenAsync(string token, TokenValidationContext context, CancellationToken cancellationToken);

    /// <summary>
    /// Checks whether the provider's metadata and keys are reachable.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Health result.</returns>
    Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken);
}
