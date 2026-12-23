using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using Platform.Configuration;
using Registry.Infrastructure.Operations;
using Platform.Observability;
using Registry.Api.Application;
using Registry.Api.Controls;
using Registry.Api.Endpoints;
using Registry.Api.Errors;
using Registry.Api.Security;
using Registry.Infrastructure.Auditing;
using Registry.Infrastructure.DependencyInjection;
using Registry.Infrastructure.Persistence;
using Platform.Configuration.Hosting;

namespace Registry.Api.Hosting;

/// <summary>
/// Composition root for the Registry API: service registration and the HTTP pipeline.
/// </summary>
public static class RegistryApiHostingExtensions
{
    /// <summary>Logical service name used for telemetry.</summary>
    public const string ServiceName = "registry-api";

    /// <summary>
    /// Registers all services the API needs.
    /// </summary>
    /// <param name="builder">Application builder.</param>
    /// <returns>The builder for chaining.</returns>
    public static WebApplicationBuilder AddRegistryApi(this WebApplicationBuilder builder)
    {
        builder.Configuration.AddPlatformSources();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);
        var services = builder.Services;

        services.Configure<RegistryOptions>(builder.Configuration.GetSection(RegistryOptions.SectionName));
        services.AddPlatformOpenApi("GatewayGovernance Registry API",
            "The AI registry: agents, MCP servers, tools, access contracts, assessments, identities and the effective policies gateways enforce. See docs/api/README.md.");
        services.AddHttpContextAccessor();
        services.AddScoped<IAuditActor, HttpAuditActor>();
        services.AddRegistryControls(builder.Configuration);
        services.AddRegistryInfrastructure(builder.Configuration);
        services.AddRegistryApplication(builder.Configuration);
        services.AddRegistrySecurity(builder.Configuration);
        services.AddPlatformObservability(
            builder.Configuration,
            ServiceName,
            tracing => tracing.AddNpgsql(),
            metrics => metrics.AddMeter(RegistryGauges.MeterName, "Platform.Audit"));

        services.AddProblemDetails();
        services.AddExceptionHandler<RegistryExceptionHandler>();
        services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower)));
        services.AddHealthChecks().AddDbContextCheck<RegistryDbContext>(tags: [HealthEndpoints.ReadinessTag]);

        return builder;
    }

    /// <summary>
    /// Configures middleware and maps every endpoint.
    /// </summary>
    /// <param name="app">Built application.</param>
    /// <returns>The application for chaining.</returns>
    public static WebApplication UseRegistryApi(this WebApplication app)
    {
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapHealthEndpoints();
        app.MapRegistryEndpoints();
        app.MapPlatformOpenApi(app.Configuration);
        return app;
    }
}
