using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Platform.Identity.Providers.Metadata;
using Platform.Identity.Providers.Saml;
using Platform.Identity.Providers.Validation;

namespace Platform.Identity.Providers.Types;

/// <summary>
/// Shared construction of validators, so provider types only decide issuers, URLs and defaults.
/// </summary>
public static class ProviderParts
{
    /// <summary>
    /// Builds an OIDC JWT validator.
    /// </summary>
    /// <param name="options">Provider options.</param>
    /// <param name="issuers">Accepted issuers.</param>
    /// <param name="metadataUrl">OIDC discovery URL.</param>
    /// <param name="defaultPrincipalClaim">Principal claim when not mapped.</param>
    /// <param name="context">Build context.</param>
    /// <returns>The validator.</returns>
    public static ITokenValidator Jwt(
        IdentityProviderOptions options, IReadOnlyCollection<string> issuers, string metadataUrl, string defaultPrincipalClaim, IdentityProviderBuildContext context) =>
        new JwtTokenValidator(
            options,
            issuers,
            defaultPrincipalClaim,
            new MetadataSource<OpenIdConnectConfiguration>(metadataUrl, new OpenIdConnectConfigurationRetriever(), options, context, c => c.SigningKeys.Count));

    /// <summary>
    /// Builds a SAML 2.0 assertion validator.
    /// </summary>
    /// <param name="options">Provider options.</param>
    /// <param name="entityId">IdP entity id.</param>
    /// <param name="metadataUrl">SAML or federation metadata URL.</param>
    /// <param name="context">Build context.</param>
    /// <returns>The validator.</returns>
    public static ITokenValidator Saml(IdentityProviderOptions options, string entityId, string metadataUrl, IdentityProviderBuildContext context) =>
        new Saml2TokenValidator(
            options,
            entityId,
            new MetadataSource<SamlIdpMetadata>(metadataUrl, new SamlMetadataRetriever(), options, context, m => m.SigningKeys.Count));

    /// <summary>
    /// Default OIDC discovery URL for an issuer.
    /// </summary>
    /// <param name="issuer">Issuer.</param>
    /// <returns>The discovery URL.</returns>
    public static string Discovery(string issuer) => $"{issuer.TrimEnd('/')}/.well-known/openid-configuration";
}
