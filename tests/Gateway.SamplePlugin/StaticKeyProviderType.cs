using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Platform.Identity;

namespace Gateway.SamplePlugin;

/// <summary>
/// Sample plugin type <c>static-key</c>: trusts JWTs signed by one configured public key (<c>publicKeyPem</c>), for a
/// partner without OIDC discovery. Shows the plugin contract: a public parameterless type implementing
/// <see cref="IIdentityProviderType"/>, depending only on the gateway's shared assemblies.
/// </summary>
public sealed class StaticKeyProviderType : IIdentityProviderType
{
    /// <inheritdoc />
    public string Name => "static-key";

    /// <inheritdoc />
    public IIdentityProvider Create(IdentityProviderOptions options, IdentityProviderBuildContext context)
    {
        var pem = context.Settings["publicKeyPem"] ?? throw new InvalidOperationException($"Identity provider '{options.Id}' requires publicKeyPem.");
        var rsa = System.Security.Cryptography.RSA.Create();
        rsa.ImportFromPem(pem);
        return new StaticKeyProvider(options, options.Require(options.Issuer, nameof(options.Issuer)), new RsaSecurityKey(rsa));
    }
}

/// <summary>
/// Validates JWTs against a single static RSA key.
/// </summary>
/// <param name="options">Provider options.</param>
/// <param name="issuer">Issuer.</param>
/// <param name="key">Trusted key.</param>
public sealed class StaticKeyProvider(IdentityProviderOptions options, string issuer, SecurityKey key) : IIdentityProvider
{
    private readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };

    /// <inheritdoc />
    public string ProviderId => options.Id;

    /// <inheritdoc />
    public IReadOnlyList<string> Issuers => [issuer];

    /// <inheritdoc />
    public IReadOnlySet<TokenRole> Roles { get; } = options.Roles.ToHashSet();

    /// <inheritdoc />
    public bool CanHandle(string tokenIssuer) => tokenIssuer == issuer;

    /// <inheritdoc />
    public async Task<ValidatedIdentity> ValidateTokenAsync(string token, TokenValidationContext context, CancellationToken cancellationToken)
    {
        var result = await _handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = issuer,
            ValidAudiences = options.Audiences,
            IssuerSigningKey = key,
            ValidAlgorithms = options.AllowedAlgorithms,
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ClockSkew = options.ClockSkew,
        });
        if (!result.IsValid) throw IdentityRejection.Unauthorized(IdentityReasons.TokenInvalid, "The token is not valid.");

        var jwt = (JsonWebToken)result.SecurityToken;
        return new ValidatedIdentity(
            ProviderId,
            context.Role,
            jwt.Subject,
            jwt.Issuer,
            result.Claims.ToDictionary(c => c.Key, c => c.Value),
            new DateTimeOffset(jwt.ValidTo, TimeSpan.Zero),
            result.ClaimsIdentity.FindFirst("persona")?.Value);
    }

    /// <inheritdoc />
    public Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ProviderHealth(ProviderId, true, "static key"));
}
