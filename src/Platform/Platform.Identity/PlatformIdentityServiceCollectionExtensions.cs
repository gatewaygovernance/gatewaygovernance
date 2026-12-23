using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Platform.Controls;
using Platform.Controls.Hosting;
using Platform.Controls.Model;
using Platform.Identity.Plugins;
using Platform.Identity.Providers;
using Platform.Identity.Replay;
using Platform.State;

namespace Platform.Identity;

/// <summary>
/// Registers token validation for a gateway: providers from the <c>IdentityProviders</c> configuration list (built-in
/// and verified plugin types), token-scopes scope enforcement, the persona-assurance and session-limit controls, and fleet-wide replay protection.
/// </summary>
public static class PlatformIdentityServiceCollectionExtensions
{
    /// <summary>Named HTTP client used for IdP metadata and JWKS retrieval.</summary>
    public const string MetadataClientName = "idp-metadata";

    /// <summary>
    /// token-scopes, overridable per identity provider. The deprecated per-provider <c>AllowUnscopedTokens</c> still turns
    /// it off for that provider, with a warning.
    /// </summary>
    public static ControlDefinition TokenScopesControl { get; } = new(
        IdentityControls.TokenScopes, "Tokens carry the scopes their identity provider must grant", SupportsAudit: true, [ControlTargetKinds.Providers])
    {
        Legacy = configuration => configuration.GetSection(IdentityProviderOptions.SectionName).GetChildren()
            .Where(entry => entry.GetValue<bool>(nameof(IdentityProviderOptions.AllowUnscopedTokens)))
            .Select(entry => new LegacyMode(
                $"{entry.Path}:{nameof(IdentityProviderOptions.AllowUnscopedTokens)}",
                ControlMode.Off,
                ControlTarget.Provider(entry[nameof(IdentityProviderOptions.Id)] ?? entry.Key))),
    };

    /// <summary>persona-assurance, per agent: the subject meets its persona's identity provider and assurance levels.</summary>
    public static ControlDefinition PersonaAssuranceControl { get; } = new(
        IdentityControls.PersonaAssurance, "Subjects meet their persona's identity provider and assurance levels", SupportsAudit: true, [ControlTargetKinds.Agents]);

    /// <summary>session-limit, per agent: the tier session limit.</summary>
    public static ControlDefinition SessionLimitControl { get; } = new(
        IdentityControls.SessionLimit, "Sessions and authentication last no longer than the agent's tier allows", SupportsAudit: true, [ControlTargetKinds.Agents]);

    /// <summary>
    /// Adds only the trusted issuer set (HI-04) for an SDK-built component (connector or agent): built-in provider
    /// types, no plugins and no controls, so a component cannot weaken token validation. token-scopes applies as configured.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="section">Returns the <c>IdentityProviders</c> section to build from, read when first resolved.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddTrustedIssuers(this IServiceCollection services, Func<IConfigurationSection> section)
    {
        services.AddHttpClient(MetadataClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(provider =>
        {
            var httpClients = provider.GetRequiredService<IHttpClientFactory>();
            var providers = IdentityProviderFactory.Create(
                section(),
                new IdentityProviderTypeRegistry(IdentityProviderTypeRegistry.BuiltIn),
                () => httpClients.CreateClient(MetadataClientName),
                provider.GetRequiredService<TimeProvider>());
            if (providers.Count == 0) throw new InvalidOperationException("At least one identity provider must be configured.");
            return new IdentityProviderRegistry(providers);
        });
        return services;
    }

    /// <summary>
    /// Adds the identity provider registry, the token-scopes, persona-assurance and session-limit controls and the replay guard. Providers come from configuration
    /// plus any <see cref="IIdentityProvider"/> registered in the container; provider types come from the built-ins,
    /// verified plugin assemblies, and any <see cref="IIdentityProviderType"/> registered in the container.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddPlatformIdentity(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddGatewayState(configuration);
        services.AddHttpClient(MetadataClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
        services.Configure<IdentityPluginOptions>(configuration.GetSection(IdentityPluginOptions.SectionName));

        services.AddSingleton(provider => new IdentityProviderTypeRegistry(
            IdentityProviderTypeRegistry.BuiltIn
                .Concat(IdentityPluginLoader.Load(provider.GetRequiredService<IOptions<IdentityPluginOptions>>().Value))
                .Concat(provider.GetServices<IIdentityProviderType>())));

        services.AddSingleton(provider =>
        {
            var httpClients = provider.GetRequiredService<IHttpClientFactory>();
            var configured = IdentityProviderFactory.Create(
                configuration.GetSection(IdentityProviderOptions.SectionName),
                provider.GetRequiredService<IdentityProviderTypeRegistry>(),
                () => httpClients.CreateClient(MetadataClientName),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetService<IControls>());
            var all = configured.Concat(provider.GetServices<IIdentityProvider>()).ToList();
            if (all.Count == 0) throw new InvalidOperationException("At least one identity provider must be configured.");
            return new IdentityProviderRegistry(all);
        });

        services.AddControl(TokenScopesControl);
        services.AddControl(PersonaAssuranceControl);
        services.AddControl(SessionLimitControl);
        services.AddStateBacked<ITokenReplayStore, RedisTokenReplayStore, InMemoryTokenReplayStore>();
        services.AddSingleton<TokenReplayGuard>();
        return services;
    }
}
