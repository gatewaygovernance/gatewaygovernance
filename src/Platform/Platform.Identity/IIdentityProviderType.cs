using Microsoft.Extensions.Configuration;

namespace Platform.Identity;

/// <summary>
/// Services available to a provider type while it builds a provider at startup.
/// </summary>
/// <param name="Settings">The provider's raw configuration entry (for type-specific settings beyond the common options).</param>
/// <param name="MetadataClient">Creates the HTTP client used for metadata and key retrieval.</param>
/// <param name="Clock">Time source.</param>
public sealed record IdentityProviderBuildContext(IConfigurationSection Settings, Func<HttpClient> MetadataClient, TimeProvider Clock);

/// <summary>
/// A kind of identity provider (<c>entra</c>, <c>keycloak</c>, <c>saml2</c>, or a plugin-supplied type). Types are
/// resolved once at startup from configuration, so there is no reflection on the request path.
/// Plugin assemblies implement this interface with a public parameterless constructor.
/// </summary>
public interface IIdentityProviderType
{
    /// <summary>
    /// Type name used in configuration.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Alternative names accepted in configuration (e.g. <c>generic-oidc</c> for <c>oidc</c>).
    /// </summary>
    IReadOnlyCollection<string> Aliases => [];

    /// <summary>
    /// Builds a provider from its configuration. Must fail (throw) on incomplete or insecure configuration.
    /// </summary>
    /// <param name="options">Common provider options (already validated).</param>
    /// <param name="context">Build services.</param>
    /// <returns>The provider.</returns>
    IIdentityProvider Create(IdentityProviderOptions options, IdentityProviderBuildContext context);
}
