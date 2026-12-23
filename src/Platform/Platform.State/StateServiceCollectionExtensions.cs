using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Platform.State;

/// <summary>
/// Registers shared-state infrastructure and a helper to pick Redis or in-memory implementations consistently.
/// </summary>
public static class StateServiceCollectionExtensions
{
    /// <summary>
    /// Adds state options and a lazily connected Redis multiplexer (used only when Redis is selected).
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddGatewayState(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<StateStoreOptions>(configuration.GetSection(StateStoreOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IConnectionMultiplexer>(provider => Platform.Connections.RedisConnections.Connect(
            provider.GetRequiredService<IOptions<StateStoreOptions>>().Value.RedisConnectionString
            ?? throw new InvalidOperationException("State:RedisConnectionString is required.")));
        return services;
    }

    /// <summary>
    /// Registers <typeparamref name="TService"/> as the Redis or in-memory implementation according to <c>State:Store</c>.
    /// </summary>
    /// <typeparam name="TService">Service type.</typeparam>
    /// <typeparam name="TRedis">Redis implementation.</typeparam>
    /// <typeparam name="TInMemory">In-memory implementation.</typeparam>
    /// <param name="services">Service collection.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddStateBacked<TService, TRedis, TInMemory>(this IServiceCollection services)
        where TService : class
        where TRedis : class, TService
        where TInMemory : class, TService
    {
        services.TryAddSingleton<TRedis>();
        services.TryAddSingleton<TInMemory>();
        services.TryAddSingleton<TService>(Resolve<TService, TRedis, TInMemory>);
        return services;
    }

    /// <summary>
    /// Resolves the Redis or in-memory implementation according to <c>State:Store</c> (for decorators).
    /// </summary>
    /// <typeparam name="TService">Service type.</typeparam>
    /// <typeparam name="TRedis">Redis implementation (must be registered).</typeparam>
    /// <typeparam name="TInMemory">In-memory implementation (must be registered).</typeparam>
    /// <param name="provider">Service provider.</param>
    /// <returns>The selected implementation.</returns>
    public static TService Resolve<TService, TRedis, TInMemory>(IServiceProvider provider)
        where TService : class
        where TRedis : class, TService
        where TInMemory : class, TService =>
        provider.GetRequiredService<IOptions<StateStoreOptions>>().Value.UseRedis()
            ? provider.GetRequiredService<TRedis>()
            : provider.GetRequiredService<TInMemory>();
}
