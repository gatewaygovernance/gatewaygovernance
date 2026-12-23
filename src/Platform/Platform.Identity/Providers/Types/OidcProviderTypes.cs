
namespace Platform.Identity.Providers.Types;

/// <summary>
/// Base for JWT-only OIDC provider types; subclasses decide the issuer and principal claim.
/// </summary>
public abstract class OidcProviderType : IIdentityProviderType
{
    /// <inheritdoc />
    public abstract string Name { get; }

    /// <inheritdoc />
    public virtual IReadOnlyCollection<string> Aliases => [];

    /// <summary>Principal claim when not mapped.</summary>
    protected virtual string DefaultPrincipalClaim => "sub";

    /// <inheritdoc />
    public IIdentityProvider Create(IdentityProviderOptions options, IdentityProviderBuildContext context)
    {
        var issuer = ResolveIssuer(options).TrimEnd('/');
        List<string> issuers = [issuer, .. options.AdditionalIssuers];
        var validator = ProviderParts.Jwt(options, issuers, options.MetadataUrl ?? ProviderParts.Discovery(issuer), DefaultPrincipalClaim, context);
        return new ConfiguredIdentityProvider(options, issuers, [validator]);
    }

    /// <summary>
    /// Resolves the issuer from the options.
    /// </summary>
    /// <param name="options">Provider options.</param>
    /// <returns>The issuer.</returns>
    public abstract string ResolveIssuer(IdentityProviderOptions options);
}

/// <summary>
/// Microsoft Entra ID (managed identities, workload identity federation, app registrations). Principal: <c>oid</c>.
/// </summary>
public sealed class EntraProviderType : OidcProviderType
{
    /// <inheritdoc />
    public override string Name => "entra";

    /// <inheritdoc />
    public override IReadOnlyCollection<string> Aliases => ["entra-id"];

    /// <inheritdoc />
    protected override string DefaultPrincipalClaim => "oid";

    /// <inheritdoc />
    public override string ResolveIssuer(IdentityProviderOptions options) =>
        $"https://login.microsoftonline.com/{options.Require(options.TenantId, nameof(options.TenantId))}/v2.0";
}

/// <summary>
/// A Keycloak realm. Principal: <c>sub</c>.
/// </summary>
public sealed class KeycloakProviderType : OidcProviderType
{
    /// <inheritdoc />
    public override string Name => "keycloak";

    /// <inheritdoc />
    public override string ResolveIssuer(IdentityProviderOptions options) =>
        $"{options.Require(options.BaseUrl, nameof(options.BaseUrl)).TrimEnd('/')}/realms/{options.Require(options.Realm, nameof(options.Realm))}";
}

/// <summary>
/// Any OpenID Connect issuer (Okta, Auth0, Ping, Cognito, Google, ...): configured issuer, standard discovery.
/// </summary>
public sealed class GenericOidcProviderType : OidcProviderType
{
    /// <inheritdoc />
    public override string Name => "oidc";

    /// <inheritdoc />
    public override IReadOnlyCollection<string> Aliases => ["generic-oidc"];

    /// <inheritdoc />
    public override string ResolveIssuer(IdentityProviderOptions options) => options.Require(options.Issuer, nameof(options.Issuer));
}
