using Gateway.Core;
using Gateway.Core.Pipeline;
using Gateway.Core.Sessions;
using Gateway.Transport.Endpoints;
using Gateway.Transport.Handlers;
using Gateway.Transport.Pipeline;
using Gateway.Transport.Protocol;
using Gateway.Transport.Sessions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.State;

namespace Gateway.Transport;

/// <summary>
/// Registers the transport layer: options, pipeline, protocol-era handling, session store (legacy revisions) and
/// protocol handlers.
/// </summary>
public static class TransportServiceCollectionExtensions
{
    /// <summary>
    /// Adds the MCP transport.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddGatewayTransport(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<GatewayOptions>(configuration.GetSection(GatewayOptions.SectionName));
        services.PostConfigure<GatewayOptions>(options =>
        {
            // Configuration binding appends to list defaults; keep each revision and origin once.
            options.SupportedProtocolVersions = options.SupportedProtocolVersions.Distinct(StringComparer.Ordinal).ToList();
            options.AllowedOrigins = options.AllowedOrigins.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        });
        services.AddGatewayState(configuration);
        services.AddStateBacked<ISessionStore, RedisSessionStore, InMemorySessionStore>();

        services.AddSingleton<IMcpMethodHandler, InitializeHandler>();
        services.AddSingleton<IMcpMethodHandler, InitializedNotificationHandler>();
        services.AddSingleton<IMcpMethodHandler, PingHandler>();
        services.AddSingleton<IMcpMethodHandler, SessionTerminateHandler>();
        services.AddSingleton<IMcpMethodHandler, DiscoverHandler>();
        services.AddSingleton<IMcpMethodHandler, SubscriptionsListenHandler>();
        services.AddSingleton<IGatewayStage, RequestMetadataStage>();
        services.AddSingleton<IGatewayStage, SessionStage>();
        services.AddSingleton<ResultShaper>();
        services.AddSingleton<McpMethodRegistry>();
        services.AddSingleton<McpPipeline>();
        services.AddSingleton<McpRequestExecutor>();
        return services;
    }
}
