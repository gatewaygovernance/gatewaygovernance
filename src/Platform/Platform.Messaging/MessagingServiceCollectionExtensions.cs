using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Messaging.Transports;
using StackExchange.Redis;

namespace Platform.Messaging;

/// <summary>
/// Registers the configured messaging transport and event handlers.
/// </summary>
public static class MessagingServiceCollectionExtensions
{
    /// <summary>
    /// Adds the transport selected by <c>Messaging:Provider</c>.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddPlatformMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<MessagingOptions>(configuration.GetSection(MessagingOptions.SectionName));
        services.TryAddSingleton<IIntegrationEventTransport>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<MessagingOptions>>().Value;
            return options.Provider switch
            {
                MessagingProvider.ServiceBus => new ServiceBusTransport(options, provider.GetRequiredService<ILogger<ServiceBusTransport>>()),
                MessagingProvider.Redis => new RedisStreamsTransport(ConnectRedis(provider, options)),
                MessagingProvider.InMemory => new InMemoryTransport(),
                _ => throw new InvalidOperationException($"Unsupported messaging provider '{options.Provider}'."),
            };
        });
        return services;
    }

    /// <summary>
    /// Registers a handler and ensures the subscriber background service is running.
    /// </summary>
    /// <typeparam name="THandler">Handler type.</typeparam>
    /// <param name="services">Service collection.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddIntegrationEventHandler<THandler>(this IServiceCollection services)
        where THandler : class, IIntegrationEventHandler
    {
        services.AddSingleton<IIntegrationEventHandler, THandler>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, IntegrationEventSubscriberService>());
        return services;
    }

    /// <summary>
    /// Reuses a registered Redis multiplexer or connects with the messaging connection string.
    /// </summary>
    private static IConnectionMultiplexer ConnectRedis(IServiceProvider provider, MessagingOptions options) =>
        provider.GetService<IConnectionMultiplexer>()
        ?? Platform.Connections.RedisConnections.Connect(options.RedisConnectionString
                                          ?? throw new InvalidOperationException("Messaging:RedisConnectionString is required for the Redis provider."));
}
