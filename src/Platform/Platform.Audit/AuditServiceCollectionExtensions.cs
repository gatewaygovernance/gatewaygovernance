using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Audit.Transports;

namespace Platform.Audit;

/// <summary>
/// Registers event sinks as keyed singletons (the key is the configuration section name, e.g. <c>Audit</c> or
/// <c>Siem</c>) that also run as hosted services.
/// </summary>
public static class AuditServiceCollectionExtensions
{
    /// <summary>The host environment of test hosts (SDK test kits and integration tests), which may use any transport.</summary>
    public const string TestingEnvironment = "Testing";

    /// <summary>
    /// Adds a sink bound from a configuration section.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <param name="sectionName">Section name, also the service key.</param>
    /// <param name="defaults">Defaults applied before binding (e.g. best-effort for SIEM).</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddEventSink(
        this IServiceCollection services, IConfiguration configuration, string sectionName, Action<EventSinkOptions>? defaults = null)
    {
        services.AddEventTransportDependencies(sectionName);
        services.AddKeyedSingleton(sectionName, (provider, _) =>
        {
            var options = new EventSinkOptions();
            defaults?.Invoke(options);
            configuration.GetSection(sectionName).Bind(options);
            if (options.FailClosed && options.Transport == EventTransportKind.None)
            {
                throw new InvalidOperationException($"{sectionName}: a fail-closed sink cannot be disabled.");
            }

            if (options.FailClosed && !IsDurable(options.Transport) && !AllowsNonDurable(provider.GetService<IHostEnvironment>()))
            {
                throw new InvalidOperationException(
                    $"{sectionName}: a fail-closed sink needs a durable transport (EventHubs or Http) outside Development; {options.Transport} loses audit events.");
            }

            return new EventSink(sectionName, options, CreateTransport(sectionName, options, provider), provider.GetRequiredService<ILoggerFactory>().CreateLogger($"Platform.Audit.{sectionName}"));
        });
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredKeyedService<EventSink>(sectionName));
        return services;
    }

    /// <summary>
    /// Registers what <see cref="CreateTransport"/> needs for a named transport (webhook client, test transport).
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="name">Transport name (configuration section).</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddEventTransportDependencies(this IServiceCollection services, string name)
    {
        services.AddHttpClient(ClientName(name));
        services.TryAddKeyedSingleton<InMemoryEventTransport>(name);
        return services;
    }

    /// <summary>
    /// Creates the configured transport (call <see cref="AddEventTransportDependencies"/> for the name first).
    /// </summary>
    /// <param name="sectionName">Transport name.</param>
    /// <param name="options">Transport settings.</param>
    /// <param name="provider">Service provider.</param>
    /// <returns>The transport.</returns>
    public static IEventTransport CreateTransport(string sectionName, EventSinkOptions options, IServiceProvider provider) => options.Transport switch
    {
        EventTransportKind.EventHubs => new EventHubsTransport(options, provider.GetRequiredService<ILoggerFactory>().CreateLogger($"Platform.Audit.{sectionName}")),
        EventTransportKind.Redis => new RedisStreamTransport(options),
        EventTransportKind.Http => new HttpEventTransport(options, provider.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName(sectionName))),
        EventTransportKind.InMemory => provider.GetRequiredKeyedService<InMemoryEventTransport>(sectionName),
        _ => new NullEventTransport(),
    };

    /// <summary>
    /// Whether a transport keeps what it accepted: process memory and an unreplicated Redis stream do not.
    /// </summary>
    /// <param name="transport">Transport.</param>
    /// <returns><c>true</c> for Event Hubs and the HTTPS webhook.</returns>
    public static bool IsDurable(EventTransportKind transport) => transport is EventTransportKind.EventHubs or EventTransportKind.Http;

    /// <summary>
    /// Whether the host may run a fail-closed sink on a non-durable transport: only in Development and test hosts. A
    /// host without an environment is treated as production.
    /// </summary>
    private static bool AllowsNonDurable(IHostEnvironment? environment) =>
        environment is not null && (environment.IsDevelopment() || environment.IsEnvironment(TestingEnvironment));

    /// <summary>
    /// Named HTTP client for a sink's webhook.
    /// </summary>
    private static string ClientName(string sectionName) => $"event-sink-{sectionName}";
}
