using LlmGateway.Host.Surfaces;
using LlmGateway.Pipeline;
using LlmGateway.Pipeline.Providers;
using LlmGateway.Pipeline.Routing;
using LlmGateway.Pipeline.Stages;
using LlmGateway.Pipeline.Telemetry;
using LlmGateway.Providers;
using LlmGateway.Providers.Anthropic;
using LlmGateway.Providers.OpenAi;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using OpenTelemetry.Trace;
using Platform.Audit;
using Platform.Configuration;
using Platform.Identity;
using Platform.Identity.Providers;
using Platform.Observability;
using Platform.Policy.Client;
using Platform.Configuration.Hosting;

namespace LlmGateway.Host;

/// <summary>
/// Composition root for the LLM Gateway.
/// </summary>
public static class LlmGatewayHost
{
    /// <summary>Logical service name for telemetry.</summary>
    public const string ServiceName = "llm-gateway";

    /// <summary>Health-check tag gating readiness.</summary>
    public const string ReadinessTag = "ready";

    /// <summary>
    /// Registers every layer.
    /// </summary>
    /// <param name="builder">Application builder.</param>
    /// <returns>The builder for chaining.</returns>
    public static WebApplicationBuilder AddLlmGateway(this WebApplicationBuilder builder)
    {
        var configuration = builder.Configuration;
        configuration.AddPlatformSources();
        builder.Services.AddPlatformOpenApi("GatewayGovernance LLM Gateway",
            "OpenAI- and Anthropic-compatible model endpoints for agents, with policy, inspection, budgets and audit; and the admin plane, which answers only on the admin port.");
        var maxRequestBytes = configuration.GetValue($"{LlmGatewayOptions.SectionName}:{nameof(LlmGatewayOptions.MaxRequestBytes)}", new LlmGatewayOptions().MaxRequestBytes);
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = maxRequestBytes;
        });

        builder.Services
            .AddLlmPipeline(configuration)
            .AddDiscoveryPipeline(LlmEndpoints.DiscoveryPipeline)
            .AddLlmAdmin(configuration)
            .AddPlatformObservability(
                configuration,
                ServiceName,
                tracing => tracing.AddSource(LlmTelemetry.SourceName).SetSampler(new AlwaysOnSampler()),
                metrics => metrics.AddMeter(LlmTelemetry.SourceName, "Platform.Audit"));

        builder.Services.AddHttpClient(ProviderHttp.ClientName).ConfigurePrimaryHttpMessageHandler(ProviderHttp.CreateHandler);
        builder.Services.AddSingleton<ProviderHttp>();
        builder.Services.TryAddKeyedSingleton<Azure.Core.TokenCredential>(ProviderTokens.CredentialKey, (_, _) => Platform.Connections.WorkloadCredential.Shared);
        builder.Services.AddSingleton<ProviderTokens>();
        builder.Services.AddSingleton<IModelProvider, OpenAiCompatibleProvider>();
        builder.Services.AddSingleton<IModelProvider, AnthropicProvider>();
        builder.Services.AddSingleton<OpenAiSurface>();
        builder.Services.AddSingleton<IStreamingResponder, OpenAiStreamingResponder>();

        builder.Services.AddHealthChecks()
            .AddCheck<IdentityProviderHealthCheck>("identity-providers", tags: [ReadinessTag])
            .AddCheck<AuditAcceptingHealthCheck>("audit-pipeline", tags: [ReadinessTag]);
        return builder;
    }

    /// <summary>
    /// Validates critical configuration (fail fast) and maps endpoints.
    /// </summary>
    /// <param name="app">Built application.</param>
    /// <returns>The application for chaining.</returns>
    public static WebApplication UseLlmGateway(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<IOptions<LlmGatewayOptions>>().Value;
        options.Validate();
        app.Services.GetRequiredService<IOptions<LlmIntegrations>>().Value.Validate(
            app.Services.GetRequiredService<IOptions<RegistryClientOptions>>().Value.BaseUrl, options.IsProduction);
        _ = app.Services.GetRequiredService<BindingCatalogSource>();
        _ = app.Services.GetRequiredService<IdentityProviderRegistry>();
        _ = app.Services.GetRequiredService<LlmPipeline>();

        app.Use(async (http, next) =>
        {
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.CacheControl = "no-store";
            InboundBaggage.Drop();
            await next(http);
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapLlmEndpoints();
        app.MapPlatformOpenApi(app.Configuration);
        if (app.Services.GetRequiredService<IOptions<LlmAdminOptions>>().Value.Port is > 0 and var adminPort) app.MapLlmAdmin(adminPort);
        app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/readyz", new HealthCheckOptions { Predicate = c => c.Tags.Contains(ReadinessTag) });
        return app;
    }
}

/// <summary>
/// Readiness: the fail-closed audit sink is accepting events, so calls will not be refused for audit.
/// </summary>
/// <param name="audit">Audit sink.</param>
public sealed class AuditAcceptingHealthCheck([FromKeyedServices(LlmGateway.Pipeline.Stages.LlmAuditSections.Audit)] EventSink audit) : IHealthCheck
{
    /// <inheritdoc />
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(audit.IsAccepting ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy($"Audit backlog is {audit.Backlog}."));
}
