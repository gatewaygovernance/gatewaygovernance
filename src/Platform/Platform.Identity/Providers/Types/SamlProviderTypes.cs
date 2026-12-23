using Platform.Identity.Providers.Validation;

namespace Platform.Identity.Providers.Types;

/// <summary>
/// A SAML 2.0 identity provider (legacy SaaS): assertions validated against the IdP's SAML metadata. <c>Issuer</c> is the
/// IdP entity id and <c>MetadataUrl</c> the metadata XML.
/// </summary>
public sealed class Saml2ProviderType : IIdentityProviderType
{
    /// <inheritdoc />
    public string Name => "saml2";

    /// <inheritdoc />
    public IReadOnlyCollection<string> Aliases => ["saml"];

    /// <inheritdoc />
    public IIdentityProvider Create(IdentityProviderOptions options, IdentityProviderBuildContext context)
    {
        var entityId = options.Require(options.Issuer, nameof(options.Issuer));
        var validator = ProviderParts.Saml(options, entityId, options.Require(options.MetadataUrl, nameof(options.MetadataUrl)), context);
        return new ConfiguredIdentityProvider(options, [entityId], [validator]);
    }
}

/// <summary>
/// On-premises Active Directory via ADFS. Bridges both protocols ADFS speaks: OIDC JWTs (issuer <c>{BaseUrl}/adfs</c>,
/// standard discovery) and SAML assertions from WS-Federation (federation metadata). Either half can be configured
/// explicitly; both are derived from <c>BaseUrl</c> when omitted.
/// </summary>
public sealed class ActiveDirectoryProviderType : IIdentityProviderType
{
    /// <inheritdoc />
    public string Name => "active-directory";

    /// <inheritdoc />
    public IReadOnlyCollection<string> Aliases => ["adfs"];

    /// <inheritdoc />
    public IIdentityProvider Create(IdentityProviderOptions options, IdentityProviderBuildContext context)
    {
        var baseUrl = options.BaseUrl?.TrimEnd('/');
        var oidcIssuer = options.Issuer ?? (baseUrl is null ? null : $"{baseUrl}/adfs");
        var federationMetadata = options.FederationMetadataUrl ?? (baseUrl is null ? null : $"{baseUrl}/FederationMetadata/2007-06/FederationMetadata.xml");
        var entityId = options.SamlEntityId ?? (baseUrl is null ? null : $"http://{new Uri(baseUrl).Host}/adfs/services/trust");

        var issuers = new List<string>();
        var validators = new List<ITokenValidator>();
        if (oidcIssuer is not null)
        {
            List<string> jwtIssuers = [oidcIssuer, .. options.AdditionalIssuers];
            issuers.AddRange(jwtIssuers);
            validators.Add(ProviderParts.Jwt(options, jwtIssuers, options.MetadataUrl ?? ProviderParts.Discovery(oidcIssuer), "sub", context));
        }

        if (federationMetadata is not null && entityId is not null)
        {
            issuers.Add(entityId);
            validators.Add(ProviderParts.Saml(options, entityId, federationMetadata, context));
        }

        return validators.Count == 0
            ? throw new InvalidOperationException($"Identity provider '{options.Id}' requires BaseUrl, or Issuer and/or FederationMetadataUrl with SamlEntityId.")
            : new ConfiguredIdentityProvider(options, issuers, validators);
    }
}
