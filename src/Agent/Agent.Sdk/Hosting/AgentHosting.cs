using Agent.Sdk.Gateways;
using Agent.Sdk.Handoff;
using Agent.Sdk.Identity;
using Agent.Sdk.Loop;
using Agent.Sdk.Prompts;
using Agent.Sdk.State;
using Agent.Sdk.Telemetry;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Platform.Audit;
using Platform.Configuration;
using Platform.Identity;
using Platform.Identity.Providers;
using Platform.Observability;
using Platform.State;

namespace Agent.Sdk.Hosting;

/// <summary>
/// Builds an agent on the SDK (ADR-0021): <c>builder.AddGovernedAgent()</c>, then <c>app.MapGovernedAgent()</c>. The
/// agent is a containerized API service (AR-F02) whose every primitive is wired here: the person's token validated and
/// forwarded, the agent's workload identity, the two gateway clients, the prompt store, the bounded loop, sealed and
/// audited state, the handoff primitive, forced log redaction, telemetry and health endpoints.
/// </summary>
public static class AgentHosting
{
    /// <summary>Health-check tag gating readiness.</summary>
    public const string ReadinessTag = "ready";

    /// <summary>Component description for the redaction check.</summary>
    private const string Component = "an agent (AR-03)";

    /// <summary>
    /// Registers the SDK.
    /// </summary>
    /// <param name="builder">Application builder.</param>
    /// <returns>The builder for chaining.</returns>
    /// <exception cref="InvalidOperationException">When log redaction is turned off.</exception>
    public static WebApplicationBuilder AddGovernedAgent(this WebApplicationBuilder builder)
    {
        var configuration = builder.Configuration;
        configuration.AddPlatformSources();
        ObservabilityExtensions.RequireRedaction(configuration, Component);
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);

        var services = builder.Services;
        services.Configure<AgentOptions>(configuration.GetSection(AgentOptions.SectionName));
        services.Configure<HandoffOptions>(configuration.GetSection(HandoffOptions.SectionName));
        services.Configure<WorkloadIdentityOptions>(configuration.GetSection(WorkloadIdentityOptions.SectionName));
        services.Configure<PromptStoreOptions>(configuration.GetSection(PromptStoreOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);

        services.AddTrustedIssuers(() => configuration.GetSection(IdentityProviderOptions.SectionName));
        services.AddSingleton<CallerAuthenticator>();
        services.AddHttpClient(FederatedWorkloadCredential.ClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
        services.TryAddSingleton<IAgentCredential, FederatedWorkloadCredential>();

        AddGateways(services);
        services.AddHttpClient(PromptStoreClient.ClientName).AddStandardResilienceHandler();
        services.TryAddSingleton<IPromptStore, PromptStoreClient>();

        services.AddGatewayState(configuration);
        services.AddStateBacked<IStateBlobs, RedisStateBlobs, InMemoryStateBlobs>();
        services.AddSingleton<SealedBlobs>();
        services.AddSingleton<ConversationStore>();
        services.AddEventSink(configuration, ContextAudit.SinkName);
        services.AddSingleton<ContextAudit>();

        services.AddHttpClient(HandoffService.ClientName).AddStandardResilienceHandler();
        services.AddHttpClient(RegistryHandoffRoutes.ClientName).AddStandardResilienceHandler();
        services.TryAddSingleton<IHandoffRoutes>(provider =>
            provider.GetRequiredService<IOptions<HandoffOptions>>().Value.Source == HandoffRouteSource.Configuration
                ? ActivatorUtilities.CreateInstance<ConfiguredHandoffRoutes>(provider)
                : ActivatorUtilities.CreateInstance<RegistryHandoffRoutes>(provider));
        services.AddSingleton<HandoffService>();
        services.AddHostedService<HandoffSweeper>();
        services.AddSingleton<AgentTurnRunner>();

        var key = configuration[$"{AgentOptions.SectionName}:{nameof(AgentOptions.Key)}"];
        services.AddPlatformObservability(
            configuration,
            string.IsNullOrWhiteSpace(key) ? "agent" : key,
            tracing => tracing.AddSource(AgentTelemetry.SourceName),
            metrics => metrics.AddMeter(AgentTelemetry.SourceName, "Platform.Audit"));
        services.AddHealthChecks()
            .AddCheck<IdentityProviderHealthCheck>("identity-providers", tags: [ReadinessTag])
            .AddCheck<AuditHealthCheck>("audit", tags: [ReadinessTag]);
        return builder;
    }

    /// <summary>
    /// Validates the agent and maps its API and health endpoints.
    /// </summary>
    /// <param name="app">Built application.</param>
    /// <returns>The application for chaining.</returns>
    /// <exception cref="InvalidOperationException">On invalid options or routing, or with log redaction off.</exception>
    public static WebApplication MapGovernedAgent(this WebApplication app)
    {
        var development = app.Environment.IsDevelopment();
        app.Services.GetRequiredService<IOptions<AgentOptions>>().Value.Validate(development);
        app.Services.GetRequiredService<IOptions<HandoffOptions>>().Value.Validate(development);
        ObservabilityExtensions.RequireRedaction(app.Configuration, Component);
        if (app.Services.GetRequiredService<IAgentCredential>() is FederatedWorkloadCredential)
        {
            app.Services.GetRequiredService<IOptions<WorkloadIdentityOptions>>().Value.Validate(development);
        }

        if (app.Services.GetRequiredService<IPromptStore>() is PromptStoreClient)
        {
            app.Services.GetRequiredService<IOptions<PromptStoreOptions>>().Value.Validate(development);
        }

        _ = app.Services.GetRequiredService<IdentityProviderRegistry>();
        _ = app.Services.GetRequiredService<SealedBlobs>();

        app.Use(async (http, next) =>
        {
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.CacheControl = "no-store";
            await next(http);
        });
        app.MapAgentEndpoints();
        app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/readyz", new HealthCheckOptions { Predicate = c => c.Tags.Contains(ReadinessTag) });
        return app;
    }

    /// <summary>
    /// The gateway clients. The LLM gateway gets the standard resilience policies with long attempts for streaming, and
    /// retries only failures, never a refusal or a rate limit (the turn reports when to retry); the MCP gateway gets a
    /// timeout and no retries, because a tool call may write.
    /// </summary>
    private static void AddGateways(IServiceCollection services)
    {
        services.AddHttpClient<LlmGatewayClient>((provider, client) =>
            {
                client.BaseAddress = WithSlash(provider.GetRequiredService<IOptions<AgentOptions>>().Value.LlmGateway.Endpoint);
                client.Timeout = Timeout.InfiniteTimeSpan;
            })
            .AddStandardResilienceHandler(resilience =>
            {
                resilience.AttemptTimeout.Timeout = TimeSpan.FromMinutes(2);
                resilience.TotalRequestTimeout.Timeout = TurnBounds.TimeoutCeiling;
                resilience.CircuitBreaker.SamplingDuration = TimeSpan.FromMinutes(4);
                resilience.Retry.MaxRetryAttempts = 2;
                resilience.Retry.ShouldHandle = attempt => ValueTask.FromResult(
                    attempt.Outcome.Exception is HttpRequestException or Polly.Timeout.TimeoutRejectedException
                    || (int?)attempt.Outcome.Result?.StatusCode >= 500);
            });
        services.AddTransient<McpRefusalHandler>();
        services.AddHttpClient(McpGatewayClient.GatewayName, client => client.Timeout = TimeSpan.FromMinutes(2)).AddHttpMessageHandler<McpRefusalHandler>();
        services.AddSingleton<McpGatewayClient>();
    }

    /// <summary>
    /// Ensures a base address ends with a slash, so relative paths append.
    /// </summary>
    private static Uri? WithSlash(Uri? uri) => uri is null || uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
}

/// <summary>
/// Ready only while audit accepts events, since the agent refuses turns it cannot audit.
/// </summary>
/// <param name="audit">The audit sink.</param>
public sealed class AuditHealthCheck([FromKeyedServices(ContextAudit.SinkName)] EventSink audit) : IHealthCheck
{
    /// <inheritdoc />
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(audit.IsAccepting ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Audit is not accepting events."));
}
