using Gateway.Core.Controls;
using Gateway.Core.Pipeline;
using Gateway.Routing.Backend;
using Gateway.Routing.Handlers;
using Gateway.Routing.Manifests;
using Gateway.Routing.Mrtr;
using Gateway.Routing.Schemas;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Platform.Controls;
using Platform.Controls.Hosting;
using Platform.Controls.Model;
using Platform.State;

namespace Gateway.Routing;

/// <summary>
/// Registers the routing layer.
/// </summary>
public static class GatewayRoutingServiceCollectionExtensions
{
    /// <summary>
    /// MG-01 backend mutual TLS, component-wide (one client certificate for every server). The deprecated
    /// <c>Backend:RequireMutualTls: false</c> still turns it off, with a warning.
    /// </summary>
    public static ControlDefinition BackendMutualTlsControl { get; } = new(GatewayControls.BackendMutualTls, "The gateway authenticates to MCP servers with mTLS", SupportsAudit: false, [])
    {
        Legacy = configuration => Legacy(configuration, $"{BackendOptions.SectionName}:{nameof(BackendOptions.RequireMutualTls)}"),
    };

    /// <summary>
    /// PL-01 manifest pinning, per server. Audit lets a changed definition through and records it; off skips the check.
    /// The deprecated <c>Backend:VerifyManifests: false</c> still turns it off, with a warning.
    /// </summary>
    public static ControlDefinition ManifestPinningControl { get; } = new(GatewayControls.ManifestPinning, "Advertised definitions match the pinned manifest", SupportsAudit: true, [ControlTargetKinds.Servers])
    {
        Legacy = configuration => Legacy(configuration, $"{BackendOptions.SectionName}:{nameof(BackendOptions.VerifyManifests)}"),
    };

    /// <summary>
    /// Maps a deprecated boolean switch set to <c>false</c> to <c>off</c>.
    /// </summary>
    private static IEnumerable<LegacyMode> Legacy(IConfiguration configuration, string setting) =>
        configuration.GetValue(setting, true) ? [] : [new LegacyMode(setting, ControlMode.Off)];

    /// <summary>
    /// Adds the tool, prompt and resource handlers, the backend client (with the mTLS handler and protocol-era
    /// selection) and multi round-trip request support.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddGatewayRouting(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<BackendOptions>(configuration.GetSection(BackendOptions.SectionName));
        services.Configure<MrtrOptions>(configuration.GetSection(MrtrOptions.SectionName));
        services.AddHttpClient(McpBackendClient.ClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(provider => BackendHttpHandlerFactory.Create(
                provider.GetRequiredService<IOptions<BackendOptions>>().Value,
                provider.GetRequiredService<IControls>().ModeFor(GatewayControls.BackendMutualTls) == ControlMode.Enforce));
        services.AddControl(BackendMutualTlsControl);
        services.AddControl(ManifestPinningControl);

        services.AddSingleton<BackendCircuitBreaker>();
        services.AddSingleton<BackendTransport>();
        services.AddSingleton<BackendProtocolSelector>();
        services.AddSingleton<McpBackendClient>();
        services.AddSingleton<ToolParamHeaders>();
        services.AddSingleton<InputRequestPolicy>();
        services.AddSingleton<RequestStateProtector>();
        services.AddStateBacked<IManifestVerdictStore, RedisManifestVerdictStore, InMemoryManifestVerdictStore>();
        services.AddSingleton<ManifestVerifier>();
        services.AddSingleton<ToolSchemaValidator>();
        services.AddSingleton<IGatewayStage, SchemaValidationStage>();
        services.AddSingleton<ProxiedRequestRunner>();
        services.AddSingleton<IMcpMethodHandler, ToolsListHandler>();
        services.AddSingleton<IMcpMethodHandler, ToolsCallHandler>();
        services.AddSingleton<IMcpMethodHandler, PromptsListHandler>();
        services.AddSingleton<IMcpMethodHandler, PromptsGetHandler>();
        services.AddSingleton<IMcpMethodHandler, ResourcesListHandler>();
        services.AddSingleton<IMcpMethodHandler, ResourceTemplatesListHandler>();
        services.AddSingleton<IMcpMethodHandler, ResourcesReadHandler>();
        return services;
    }
}
