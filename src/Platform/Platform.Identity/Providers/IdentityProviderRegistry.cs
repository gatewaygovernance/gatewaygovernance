
namespace Platform.Identity.Providers;

/// <summary>
/// Selects the provider for a token by its format, its (unvalidated) issuer and the role it is presented in, then
/// delegates full validation. A token from an issuer not trusted for that role is rejected before any validation work.
/// </summary>
/// <param name="providers">All configured providers.</param>
public sealed class IdentityProviderRegistry(IEnumerable<IIdentityProvider> providers)
{
    private readonly IReadOnlyList<IIdentityProvider> _providers = providers.ToList();

    /// <summary>All configured providers (for health checks and protected-resource metadata).</summary>
    public IReadOnlyList<IIdentityProvider> Providers => _providers;

    /// <summary>
    /// Validates a token presented in the given role.
    /// </summary>
    /// <param name="token">Raw token.</param>
    /// <param name="context">Validation context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The validated identity.</returns>
    /// <exception cref="IdentityRejection">When the token is malformed, its issuer is untrusted for the role, or validation fails.</exception>
    public Task<ValidatedIdentity> ValidateAsync(string token, TokenValidationContext context, CancellationToken cancellationToken)
    {
        var header = UnvalidatedToken.Read(token);
        var provider = _providers.FirstOrDefault(p => p.Roles.Contains(context.Role) && p.Formats.Contains(header.Format) && p.CanHandle(header.Issuer))
                       ?? throw IdentityRejection.Unauthorized(
                           IdentityReasons.IssuerNotTrusted,
                           $"The {context.Role.ToString().ToLowerInvariant()} token issuer is not trusted for that role.");
        return provider.ValidateTokenAsync(token, context with { Format = header.Format }, cancellationToken);
    }
}
