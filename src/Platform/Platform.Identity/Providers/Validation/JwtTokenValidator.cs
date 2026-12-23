using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Platform.Identity.Providers.Metadata;

namespace Platform.Identity.Providers.Validation;

/// <summary>
/// Validates JWTs from an OpenID Connect issuer using discovery metadata and its JWKS: exact issuer, configured
/// audiences, asymmetric algorithms only, signed tokens with expiry. A token signed with a key id the cached JWKS
/// lacks triggers one inline JWKS refresh and a retry (key rollover).
/// </summary>
/// <param name="options">Provider options.</param>
/// <param name="issuers">Accepted issuers.</param>
/// <param name="defaultPrincipalClaim">Principal claim for this provider type.</param>
/// <param name="metadata">Issuer metadata.</param>
public sealed class JwtTokenValidator(
    IdentityProviderOptions options,
    IReadOnlyCollection<string> issuers,
    string defaultPrincipalClaim,
    MetadataSource<OpenIdConnectConfiguration> metadata) : ITokenValidator
{
    private readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };

    /// <inheritdoc />
    public TokenFormat Format => TokenFormat.Jwt;

    /// <inheritdoc />
    public string DefaultPrincipalClaim => defaultPrincipalClaim;

    /// <inheritdoc />
    public ReplayProtection DefaultReplay => ReplayProtection.None;

    /// <inheritdoc />
    public async Task<ValidatedToken> ValidateAsync(string token, CancellationToken cancellationToken)
    {
        var configuration = await metadata.GetAsync(cancellationToken);
        var result = await _handler.ValidateTokenAsync(token, Parameters(configuration));
        if (!result.IsValid && result.Exception is SecurityTokenSignatureKeyNotFoundException
                            && await metadata.ForceRefreshAsync(cancellationToken) is { } refreshed)
        {
            result = await _handler.ValidateTokenAsync(token, Parameters(refreshed));
        }

        if (!result.IsValid) throw IdentityRejection.Unauthorized(IdentityReasons.TokenInvalid, "The token is not valid.");

        var jwt = (JsonWebToken)result.SecurityToken;
        var issued = jwt.IssuedAt != DateTime.MinValue ? jwt.IssuedAt : jwt.ValidFrom != DateTime.MinValue ? jwt.ValidFrom : DateTime.UtcNow;
        TokenLifetime.Check(new DateTimeOffset(issued, TimeSpan.Zero), new DateTimeOffset(jwt.ValidTo, TimeSpan.Zero), options);
        return new ValidatedToken(
            result.ClaimsIdentity,
            jwt.Issuer,
            new DateTimeOffset(jwt.ValidTo, TimeSpan.Zero),
            string.IsNullOrEmpty(jwt.Id) ? null : jwt.Id,
            OneTimeUse: false);
    }

    /// <inheritdoc />
    public Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken) => metadata.CheckHealthAsync(cancellationToken);

    /// <summary>
    /// Builds strict validation parameters.
    /// </summary>
    private TokenValidationParameters Parameters(OpenIdConnectConfiguration configuration) => new()
    {
        ValidIssuers = issuers,
        ValidAudiences = options.Audiences,
        IssuerSigningKeys = configuration.SigningKeys,
        ValidAlgorithms = options.AllowedAlgorithms,
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        RequireExpirationTime = true,
        RequireSignedTokens = true,
        RequireAudience = true,
        ClockSkew = options.ClockSkew,
    };
}
