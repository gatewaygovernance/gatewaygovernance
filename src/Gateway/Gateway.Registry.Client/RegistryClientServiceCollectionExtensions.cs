using Gateway.Core.Integrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Platform.Controls.Model;
using Platform.Policy.Client;

namespace Gateway.Registry.Client;

/// <summary>
/// Registers the registry client and the registry's confirmation of controls-file exceptions.
/// </summary>
public static class RegistryClientServiceCollectionExtensions
{
    /// <summary>
    /// Adds the registry policy client (<see cref="RegistryPolicyClient"/>) and <see cref="RegistryExceptionVerifier"/>,
    /// which applies when <c>Integrations:Policy</c> is <c>registry</c>. The host selects the client as the
    /// <see cref="IPolicySource"/> in that case too.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddRegistryClient(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddRegistryPolicyClient(configuration);
        services.AddSingleton(provider => new RegistryExceptionVerification(
            provider.GetRequiredService<IOptions<GatewayIntegrations>>().Value.Policy == GatewayIntegrations.RegistryPolicy));
        services.AddSingleton<IControlExceptionVerifier, RegistryExceptionVerifier>();
        return services;
    }
}
