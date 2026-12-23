using System.Security.Claims;
using System.Xml;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Tokens.Saml2;
using Platform.Identity.Providers.Metadata;
using Platform.Identity.Providers.Validation;

namespace Platform.Identity.Providers.Saml;

/// <summary>
/// Validates signed SAML 2.0 assertions (legacy SaaS and ADFS) against the IdP's metadata: XML signature with a metadata
/// certificate and a SHA-2 algorithm, exact issuer, audience restriction, and validity window. Assertions are bearer
/// credentials, so they are bound to the first agent that presents them unless configured otherwise.
/// </summary>
/// <param name="options">Provider options.</param>
/// <param name="entityId">Expected IdP entity id.</param>
/// <param name="metadata">IdP metadata.</param>
public sealed class Saml2TokenValidator(IdentityProviderOptions options, string entityId, MetadataSource<SamlIdpMetadata> metadata) : ITokenValidator
{
    /// <summary>XML-DSig signature algorithms accepted (SHA-1 is not).</summary>
    private static readonly string[] SignatureAlgorithms =
    [
        SecurityAlgorithms.RsaSha256Signature,
        SecurityAlgorithms.RsaSha384Signature,
        SecurityAlgorithms.RsaSha512Signature,
        SecurityAlgorithms.EcdsaSha256Signature,
        SecurityAlgorithms.EcdsaSha384Signature,
        SecurityAlgorithms.EcdsaSha512Signature,
    ];

    private readonly FleetReplaySaml2Handler _handler = new();

    /// <inheritdoc />
    public TokenFormat Format => TokenFormat.Saml2;

    /// <inheritdoc />
    public string DefaultPrincipalClaim => ClaimTypes.NameIdentifier;

    /// <inheritdoc />
    public ReplayProtection DefaultReplay => ReplayProtection.BindToActor;

    /// <inheritdoc />
    public async Task<ValidatedToken> ValidateAsync(string token, CancellationToken cancellationToken)
    {
        var xml = UnvalidatedToken.SamlXml(token);
        var idp = await metadata.GetAsync(cancellationToken);
        try
        {
            return Validate(xml, idp);
        }
        catch (SecurityTokenSignatureKeyNotFoundException)
        {
            // Possibly a certificate rollover: retry once against freshly fetched metadata below.
        }

        var refreshed = await metadata.ForceRefreshAsync(cancellationToken) ?? throw Invalid();
        try
        {
            return Validate(xml, refreshed);
        }
        catch (SecurityTokenSignatureKeyNotFoundException)
        {
            throw Invalid();
        }
    }

    /// <inheritdoc />
    public Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken) => metadata.CheckHealthAsync(cancellationToken);

    /// <summary>
    /// Validates the assertion XML against one metadata snapshot. A key-not-found failure is rethrown so the caller can
    /// refresh metadata (certificate rollover); every other failure is a 401.
    /// </summary>
    private ValidatedToken Validate(string xml, SamlIdpMetadata idp)
    {
        if (!string.Equals(idp.EntityId, entityId, StringComparison.Ordinal))
        {
            throw IdentityRejection.Unavailable(IdentityReasons.IssuerMetadataUnavailable, $"Identity provider '{options.Id}' metadata does not match its configured entity id.");
        }

        try
        {
            var principal = _handler.ValidateToken(xml, Parameters(idp), out var securityToken);
            var assertion = ((Saml2SecurityToken)securityToken).Assertion;
            var expiry = assertion.Conditions?.NotOnOrAfter ?? throw new SecurityTokenNoExpirationException("Assertion has no NotOnOrAfter.");
            TokenLifetime.Check(new DateTimeOffset(assertion.IssueInstant, TimeSpan.Zero), new DateTimeOffset(expiry, TimeSpan.Zero), options);
            return new ValidatedToken(
                (ClaimsIdentity)principal.Identity!,
                assertion.Issuer.Value,
                new DateTimeOffset(expiry, TimeSpan.Zero),
                assertion.Id.Value,
                assertion.Conditions.OneTimeUse);
        }
        catch (Exception ex) when (ex is (SecurityTokenException and not SecurityTokenSignatureKeyNotFoundException) or XmlException or ArgumentException or InvalidOperationException)
        {
            throw Invalid();
        }
    }

    /// <summary>
    /// The structured rejection for an invalid assertion.
    /// </summary>
    private static IdentityRejection Invalid() => IdentityRejection.Unauthorized(IdentityReasons.TokenInvalid, "The assertion is not valid.");

    /// <summary>
    /// Builds strict validation parameters. Replay is enforced by the gateway's distributed replay guard, not here.
    /// </summary>
    private TokenValidationParameters Parameters(SamlIdpMetadata idp) => new()
    {
        ValidIssuer = entityId,
        ValidAudiences = options.Audiences,
        IssuerSigningKeys = idp.SigningKeys,
        ValidAlgorithms = SignatureAlgorithms,
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        RequireExpirationTime = true,
        RequireSignedTokens = true,
        RequireAudience = true,
        ClockSkew = options.ClockSkew,
    };

    /// <summary>
    /// The SAML handler with <c>OneTimeUse</c> enforcement deferred: the handler refuses such assertions by default, and a
    /// process-local check would miss replays on other replicas. Single use is enforced fleet-wide by
    /// <see cref="Replay.TokenReplayGuard"/> after validation (the identity is marked <see cref="ReplayProtection.SingleUse"/>).
    /// </summary>
    private sealed class FleetReplaySaml2Handler : Saml2SecurityTokenHandler
    {
        /// <inheritdoc />
        protected override void ValidateOneTimeUseCondition(Saml2SecurityToken securityToken, TokenValidationParameters validationParameters)
        {
        }
    }
}
