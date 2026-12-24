using Gateway.Core.Forwarding;
using Gateway.Core.Pipeline;
using Gateway.Identity.Exchange;
using Gateway.Identity.Forwarding;
using Gateway.Identity.Forwarding.Secrets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Platform.Controls.Reporting;
using Platform.Identity;

namespace Gateway.Identity;

/// <summary>
/// Registers the identity layer: token validation from <c>Platform.Identity</c>, the dual-token stage with replay
/// protection, and the credential forwarding strategies (token exchange, passthrough, and gateway-injected third-party
/// credentials from the mounted secret store). Passthrough also reports, at startup, when backend-mtls leaves it refused.
/// </summary>
public static class GatewayIdentityServiceCollectionExtensions
{
    /// <summary>Named HTTP client used for token exchange.</summary>
    public const string ExchangeClientName = "token-exchange";

    /// <summary>
    /// Adds token validation (<see cref="PlatformIdentityServiceCollectionExtensions.AddPlatformIdentity"/>), the dual-token
    /// stage and forwarding strategies.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddGatewayIdentity(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddPlatformIdentity(configuration);
        services.AddSingleton<IGatewayStage, DualTokenStage>();

        services.AddSingleton<PassthroughForwardingStrategy>();
        services.AddSingleton<ICredentialForwardingStrategy>(provider => provider.GetRequiredService<PassthroughForwardingStrategy>());
        services.AddSingleton<IControlsWarningSource>(provider => provider.GetRequiredService<PassthroughForwardingStrategy>());
        services.Configure<SecretStoreOptions>(configuration.GetSection(SecretStoreOptions.SectionName));
        services.TryAddSingleton<ISecretStore, MountedSecretStore>();
        services.AddSingleton<ICredentialForwardingStrategy, GatewayInjectedForwardingStrategy>();
        services.AddSingleton<CredentialForwarder>();
        return services.AddTokenExchange(configuration);
    }

    /// <summary>
    /// Adds the <c>token-exchange</c> strategy, its per-IdP clients and the in-process exchanged-token cache.
    /// </summary>
    private static IServiceCollection AddTokenExchange(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<TokenExchangeOptions>()
            .Bind(configuration.GetSection(TokenExchangeOptions.SectionName))
            .Validate(o =>
            {
                o.Validate();
                return true;
            })
            .ValidateOnStart();
        services.AddHttpClient(ExchangeClientName);

        services.TryAddSingleton<ExchangedTokenCache>();
        services.AddSingleton<IAgentCredentialCache>(provider => provider.GetRequiredService<ExchangedTokenCache>());
        services.AddSingleton<ICredentialForwardingStrategy, TokenExchangeForwardingStrategy>();
        return services;
    }
}
