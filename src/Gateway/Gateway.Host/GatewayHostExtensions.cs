using Gateway.Admin;
using Gateway.Audit;
using Gateway.Core;
using Gateway.Core.Controls;
using Gateway.Core.Integrations;
using Gateway.Core.Sessions;
using Gateway.Identity;
using Gateway.Inspection;
using Gateway.Policy;
using Gateway.Policy.Sources;
using Gateway.RateLimiting;
using Gateway.Registry.Client;
using Gateway.Routing;
using Gateway.Routing.Backend;
using Gateway.Transport;
using Gateway.Transport.Endpoints;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using OpenTelemetry.Trace;
using Platform.Configuration;
using Platform.Controls.Hosting;
using Platform.Controls.Reporting;
using Platform.Identity;
using Platform.Identity.Providers;
using Platform.Observability;
using Platform.Policy.Client;
using Platform.Configuration.Hosting;

namespace Gateway.Host;

/// <summary>
/// Composition root for the MCP Gateway.
/// </summary>
public static class GatewayHostExtensions
{
    /// <summary>Logical service name for telemetry.</summary>
    public const string ServiceName = "mcp-gateway";

    /// <summary>Health-check tag gating readiness.</summary>
    public const string ReadinessTag = "ready";


    /// <summary>
    /// Registers every gateway layer.
    /// </summary>
    /// <param name="builder">Application builder.</param>
    /// <returns>The builder for chaining.</returns>
    public static WebApplicationBuilder AddMcpGateway(this WebApplicationBuilder builder)
    {
        var configuration = builder.Configuration;
        configuration.AddPlatformSources();

        builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);

        builder.Services.AddPlatformOpenApi("GatewayGovernance MCP Gateway",
            "The MCP endpoint (Streamable HTTP, JSON-RPC; see docs/api/mcp-gateway.md for the protocol) and the admin plane, which answers only on the admin port.");
        builder.Services
            .AddPlatformControls(configuration, GatewayControls.Component)
            .AddGatewayTransport(configuration)
            .AddGatewayIdentity(configuration)
            .AddRegistryClient(configuration)
            .AddGatewayPolicy(configuration)
            .AddGatewayRateLimiting(configuration)
            .AddGatewayInspection(configuration)
            .AddGatewayAudit(configuration)
            .AddGatewayRouting(configuration)
            .AddGatewayAdmin(configuration)
            .AddPlatformObservability(
                configuration,
                ServiceName,
                tracing => tracing.AddSource(GatewayTelemetry.SourceName).SetSampler(new GatewaySampler(configuration.GetValue("Telemetry:SampleRatio", 1.0))),
                metrics => metrics.AddMeter(GatewayTelemetry.SourceName, "Platform.Audit"));

        builder.Services.AddPolicySource(configuration);

        builder.Services.AddHealthChecks()
            .AddCheck<IdentityProviderHealthCheck>("identity-providers", tags: [ReadinessTag])
            .AddCheck<StateStoreHealthCheck>("state-store", tags: [ReadinessTag])
            .AddCheck<DrainHealthCheck>("drain", tags: [ReadinessTag])
            .AddCheck<AuditPipelineHealthCheck>("audit-pipeline", tags: [ReadinessTag]);
        builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = configuration.GetValue("Gateway:ShutdownTimeout", TimeSpan.FromSeconds(30)));
        return builder;
    }

    /// <summary>
    /// Selects the policy source from <c>Integrations:Policy</c> (ADR-0011 decision 4): the registry client, or a
    /// static policy file for a gateway deployed without the registry. The choice is also reported with the controls.
    /// </summary>
    private static IServiceCollection AddPolicySource(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<GatewayIntegrations>(configuration.GetSection(GatewayIntegrations.SectionName));
        services.AddSingleton<FilePolicySource>();
        services.TryAddSingleton<IPolicySource>(provider =>
            provider.GetRequiredService<IOptions<GatewayIntegrations>>().Value.Policy == GatewayIntegrations.FilePolicy
                ? provider.GetRequiredService<FilePolicySource>()
                : provider.GetRequiredService<RegistryPolicyClient>());
        services.AddSingleton(provider => new ComponentIntegrations(provider.GetRequiredService<IOptions<GatewayIntegrations>>().Value.Describe()));
        return services;
    }

    /// <summary>
    /// Validates critical configuration (fail fast) and maps endpoints.
    /// </summary>
    /// <param name="app">Built application.</param>
    /// <returns>The application for chaining.</returns>
    public static WebApplication UseMcpGateway(this WebApplication app)
    {
        app.Services.GetRequiredService<IOptions<GatewayIntegrations>>().Value.Validate(app.Services.GetRequiredService<IOptions<RegistryClientOptions>>().Value.BaseUrl);
        _ = app.Services.GetRequiredService<IPolicySource>();
        _ = app.Services.GetRequiredService<IdentityProviderRegistry>();
        _ = app.Services.GetRequiredService<ISessionStore>();
        app.Services.GetRequiredService<IOptions<BackendOptions>>().Value.Validate(
            app.Services.GetRequiredService<Platform.Controls.IControls>().ModeFor(GatewayControls.BackendMutualTls) == Platform.Controls.Model.ControlMode.Enforce);

        app.UseGatewaySecurityHeaders();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapMcpEndpoints();
        app.MapPlatformOpenApi(app.Configuration);
        if (app.Services.GetRequiredService<IOptions<AdminOptions>>().Value.Port is > 0 and var adminPort)
        {
            app.MapGatewayAdmin(adminPort);
        }

        app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/readyz", new HealthCheckOptions { Predicate = c => c.Tags.Contains(ReadinessTag) });
        return app;
    }
}
