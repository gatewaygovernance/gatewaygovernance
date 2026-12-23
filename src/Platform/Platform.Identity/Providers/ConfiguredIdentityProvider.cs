using System.Security.Claims;
using Platform.Identity.Assurance;
using Platform.Identity.Providers.Validation;

namespace Platform.Identity.Providers;

/// <summary>
/// An identity provider assembled from configuration: one or more format validators (JWT, SAML) plus the shared claim
/// mapping (principal, persona, environment) and replay settings. Every built-in type produces one of these; they differ
/// only in defaults and validators.
/// </summary>
public sealed class ConfiguredIdentityProvider : IIdentityProvider
{
    private readonly IdentityProviderOptions _options;
    private readonly HashSet<string> _issuers;
    private readonly IReadOnlyDictionary<TokenFormat, ITokenValidator> _validators;

    /// <summary>
    /// Creates the provider.
    /// </summary>
    /// <param name="options">Provider options.</param>
    /// <param name="issuers">Accepted issuers (OIDC issuers and/or SAML entity ids).</param>
    /// <param name="validators">Validators, at most one per format.</param>
    public ConfiguredIdentityProvider(IdentityProviderOptions options, IEnumerable<string> issuers, IReadOnlyList<ITokenValidator> validators)
    {
        if (validators.Count == 0) throw new InvalidOperationException($"Identity provider '{options.Id}' has no token validators.");
        _options = options;
        _issuers = new HashSet<string>(issuers.Select(i => i.TrimEnd('/')), StringComparer.Ordinal);
        _validators = validators.ToDictionary(v => v.Format);
        Roles = options.Roles.ToHashSet();
        Formats = _validators.Keys.ToHashSet();
    }

    /// <inheritdoc />
    public string ProviderId => _options.Id;

    /// <inheritdoc />
    public IReadOnlyList<string> Issuers => _issuers.Order(StringComparer.Ordinal).ToList();

    /// <inheritdoc />
    public IReadOnlySet<TokenRole> Roles { get; }

    /// <inheritdoc />
    public IReadOnlySet<TokenFormat> Formats { get; }

    /// <inheritdoc />
    public bool CanHandle(string issuer) => _issuers.Contains(issuer.TrimEnd('/'));

    /// <inheritdoc />
    public async Task<ValidatedIdentity> ValidateTokenAsync(string token, TokenValidationContext context, CancellationToken cancellationToken)
    {
        var validator = _validators.GetValueOrDefault(context.Format)
                        ?? throw IdentityRejection.Unauthorized(IdentityReasons.TokenInvalid, "The token format is not accepted from this issuer.");
        var validated = await validator.ValidateAsync(token, cancellationToken);
        return Map(validated, validator, context);
    }

    /// <inheritdoc />
    public async Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken)
    {
        var results = await Task.WhenAll(_validators.Values.Select(v => v.CheckHealthAsync(cancellationToken)));
        return new ProviderHealth(ProviderId, results.All(r => r.Healthy), string.Join("; ", results.Select(r => r.Detail)));
    }

    /// <summary>
    /// Applies claim mappings, persona translation, environment binding and replay settings.
    /// </summary>
    private ValidatedIdentity Map(ValidatedToken token, ITokenValidator validator, TokenValidationContext context)
    {
        var principalClaim = _options.MappedClaim(IdentityProviderOptions.PrincipalMapping, validator.DefaultPrincipalClaim)!;
        var principal = token.Identity.FindFirst(principalClaim)?.Value
                        ?? throw IdentityRejection.Unauthorized(IdentityReasons.TokenInvalid, $"The token has no '{principalClaim}' claim.");

        CheckEnvironment(token.Identity, context.ExpectedEnvironment);

        var replay = token.OneTimeUse ? ReplayProtection.SingleUse : _options.ReplayProtection ?? validator.DefaultReplay;
        if (replay != ReplayProtection.None && token.TokenId is null)
        {
            throw IdentityRejection.Unauthorized(IdentityReasons.TokenInvalid, "The token has no id, so it cannot be protected against replay.");
        }

        var claims = Flatten(token.Identity);
        return new ValidatedIdentity(
            ProviderId,
            context.Role,
            principal,
            token.Issuer,
            claims,
            token.Expiry,
            Persona(token.Identity, context.Role),
            token.TokenId,
            replay,
            Assurance: TokenAssurance.Read(claims, _options.Assurance));
    }

    /// <summary>
    /// Reads the persona and translates it through <c>PersonaValues</c>; an untranslatable subject persona is refused.
    /// </summary>
    private string? Persona(ClaimsIdentity identity, TokenRole role)
    {
        var raw = identity.FindFirst(_options.MappedClaim(IdentityProviderOptions.PersonaMapping, "persona")!)?.Value;
        if (raw is null || _options.PersonaValues.Count == 0) return raw;
        if (_options.PersonaValues.TryGetValue(raw, out var persona)) return persona;
        return role == TokenRole.Subject
            ? throw IdentityRejection.Forbidden(IdentityReasons.PersonaUnknown, "The subject's persona is not recognized.")
            : null;
    }

    /// <summary>
    /// When an environment claim is mapped, the token must name the gateway's environment.
    /// </summary>
    private void CheckEnvironment(ClaimsIdentity identity, string? expected)
    {
        var claim = _options.MappedClaim(IdentityProviderOptions.EnvironmentMapping);
        if (claim is null || expected is null) return;
        if (!string.Equals(identity.FindFirst(claim)?.Value, expected, StringComparison.OrdinalIgnoreCase))
        {
            throw IdentityRejection.Forbidden(IdentityReasons.EnvironmentMismatch, "The token is not valid for this environment.");
        }
    }

    /// <summary>
    /// Flattens claims into a dictionary (multi-valued claims become arrays).
    /// </summary>
    private static IReadOnlyDictionary<string, object> Flatten(ClaimsIdentity identity) =>
        identity.Claims
            .GroupBy(c => c.Type)
            .ToDictionary(g => g.Key, g => g.Count() == 1 ? (object)g.First().Value : g.Select(c => c.Value).ToArray());
}
