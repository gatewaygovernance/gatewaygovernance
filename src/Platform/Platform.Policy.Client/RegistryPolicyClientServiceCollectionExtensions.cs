using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Platform.Policy.Client.Auth;

namespace Platform.Policy.Client;

/// <summary>
/// Registers the registry policy client with retry, timeout and circuit-breaker policies.
/// </summary>
public static class RegistryPolicyClientServiceCollectionExtensions
{
    /// <summary>Named HTTP client for the OAuth token endpoint.</summary>
    public const string TokenClientName = "registry-token";

    /// <summary>
    /// Adds the registry policy client (<see cref="RegistryPolicyClient"/>) and the configured token source. The host
    /// selects it as the <see cref="IPolicySource"/> when policy comes from the registry.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddRegistryPolicyClient(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RegistryClientOptions>(configuration.GetSection(RegistryClientOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient(TokenClientName, client => client.Timeout = TimeSpan.FromSeconds(10));

        services.AddSingleton<IRegistryTokenSource>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<RegistryClientOptions>>();
            return options.Value.AuthMode switch
            {
                RegistryAuthMode.ManagedIdentity => new ManagedIdentityTokenSource(options),
                RegistryAuthMode.ClientCredentials => new ClientCredentialsTokenSource(
                    provider.GetRequiredService<IHttpClientFactory>().CreateClient(TokenClientName), options, provider.GetRequiredService<TimeProvider>()),
                _ => new NoTokenSource(),
            };
        });

        services.AddHttpClient(RegistryPolicyClient.ClientName, (provider, client) =>
                client.BaseAddress = new Uri(provider.GetRequiredService<IOptions<RegistryClientOptions>>().Value.BaseUrl))
            .AddStandardResilienceHandler(resilience =>
            {
                resilience.AttemptTimeout.Timeout = TimeSpan.FromSeconds(2);
                resilience.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(5);
                resilience.Retry.MaxRetryAttempts = 2;
                resilience.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(30);
            });

        services.TryAddSingleton<RegistryPolicyClient>();
        return services;
    }
}
