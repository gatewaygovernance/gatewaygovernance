using Platform.Controls.Model;

namespace Platform.Identity.Providers.Scopes;

/// <summary>
/// Wraps every configured provider (built-in and plugin types alike) so scope validation (token-scopes) cannot be skipped by
/// a provider implementation: after the inner provider validates issuer, audience, signature and expiry, the token's
/// scopes are read from the configured scope claims and every <see cref="IdentityProviderOptions.RequiredScopes"/>
/// entry must be present. The validated identity carries the scopes it was found to hold. The check follows the token-scopes
/// mode for the provider: <c>audit</c> lets the token through with a finding, <c>off</c> skips it. A provider with no
/// required scopes fails every enforced or audited check, so an expired exception cannot leave it unchecked.
/// </summary>
public sealed class ScopeEnforcingIdentityProvider : IIdentityProvider
{
    private readonly IIdentityProvider _inner;
    private readonly IReadOnlyList<string> _scopeClaims;
    private readonly Func<ControlMode> _mode;

    /// <summary>
    /// Creates the wrapper.
    /// </summary>
    /// <param name="inner">Provider that validates the token.</param>
    /// <param name="options">The provider's options (required scopes and scope claims).</param>
    /// <param name="mode">The token-scopes mode in force for this provider.</param>
    public ScopeEnforcingIdentityProvider(IIdentityProvider inner, IdentityProviderOptions options, Func<ControlMode> mode)
    {
        _inner = inner;
        _scopeClaims = options.EffectiveScopeClaims;
        _mode = mode;
        RequiredScopes = [.. options.RequiredScopes.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Scopes every token from this provider must carry (empty for an unscoped exception).</summary>
    public IReadOnlyList<string> RequiredScopes { get; }

    /// <inheritdoc />
    public string ProviderId => _inner.ProviderId;

    /// <inheritdoc />
    public IReadOnlyList<string> Issuers => _inner.Issuers;

    /// <inheritdoc />
    public IReadOnlySet<TokenRole> Roles => _inner.Roles;

    /// <inheritdoc />
    public IReadOnlySet<TokenFormat> Formats => _inner.Formats;

    /// <inheritdoc />
    public bool CanHandle(string issuer) => _inner.CanHandle(issuer);

    /// <inheritdoc />
    public async Task<ValidatedIdentity> ValidateTokenAsync(string token, TokenValidationContext context, CancellationToken cancellationToken)
    {
        var identity = await _inner.ValidateTokenAsync(token, context, cancellationToken);
        var scopes = TokenScopes.Read(identity.Claims, _scopeClaims);
        var mode = _mode();
        if (mode == ControlMode.Off || (RequiredScopes.Count > 0 && RequiredScopes.All(scopes.Contains))) return identity with { Scopes = scopes };

        if (mode == ControlMode.Audit)
        {
            var finding = ControlFinding.Format(IdentityControls.TokenScopes, IdentityReasons.ScopeInsufficient);
            return identity with { Scopes = scopes, AuditFindings = [.. identity.AuditFindings ?? [], finding] };
        }

        throw IdentityRejection.Forbidden(
            IdentityReasons.ScopeInsufficient,
            $"The {context.Role.ToString().ToLowerInvariant()} token does not carry the scopes the gateway requires.");
    }

    /// <inheritdoc />
    public Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken) => _inner.CheckHealthAsync(cancellationToken);
}
