using System.Threading.RateLimiting;
using Evaluation.Harness.Scoring;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;
using Observability.Api.Endpoints;
using Observability.Api.Ingestion;
using Observability.Api.Replay;
using Observability.Api.Security;
using Observability.Api.Views;
using Observability.Api.Workers;
using Observability.Core.Directory;
using Observability.Core.Health;
using Observability.Core.Ingestion;
using Observability.Core.Online;
using Observability.Core.Replay;
using Observability.Core.Security;
using Observability.Core.Storage;
using Observability.Store;
using OpenTelemetry.Instrumentation.AspNetCore;
using Platform.Alerts;
using Platform.Audit;
using Platform.Configuration;
using Platform.Messaging;
using Platform.Observability;
using Platform.Observability.Logging;
using Platform.Policy.Client;
using Platform.Policy.Client.Auth;
using Platform.State;
using Platform.Configuration.Hosting;

namespace Observability.Api.Hosting;

/// <summary>
/// Wires the control plane (ADR-0023): JWT bearer authentication and the control-plane roles, the PostgreSQL store,
/// the registry directory, the fail-closed access audit, ingestion, views, alerts, onboarding and the background jobs.
/// </summary>
public static class ObservabilityHosting
{
    /// <summary>Connection string name.</summary>
    public const string ConnectionStringName = "Observability";

    /// <summary>
    /// Adds the service's dependencies.
    /// </summary>
    /// <param name="builder">Application builder.</param>
    /// <returns>The builder.</returns>
    public static WebApplicationBuilder AddObservabilityService(this WebApplicationBuilder builder)
    {
        builder.Configuration.AddPlatformSources();
        var services = builder.Services;
        var configuration = builder.Configuration;
        services.AddPlatformOpenApi("GatewayGovernance Control Plane API",
            "Observability for agents: OTLP ingestion from the platform collector, trace search, dashboards, roll-ups, feedback, dataset export, replays and stack health.");
        var section = configuration.GetSection(ObservabilityOptions.SectionName);
        var settings = section.Get<ObservabilityOptions>() ?? new ObservabilityOptions();
        settings.Validate();

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = settings.MaxRequestBytes;
        });
        services.Configure<ObservabilityOptions>(section);
        services.Configure<JobOptions>(configuration.GetSection(JobOptions.SectionName));
        services.Configure<OnlineEvaluationOptions>(configuration.GetSection($"{ObservabilityOptions.SectionName}:OnlineEvaluation"));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(LogRedactor.Default);
        services.AddRequestDecompression();

        AddStore(services, configuration);
        AddDirectory(services, configuration);
        AddAuthentication(services, configuration);

        services.AddEventSink(configuration, AccessAudit.SinkName);
        services.AddSingleton<AccessAudit>();
        services.AddSingleton<ViewerScope>();
        services.AddSingleton(provider => new SpanNormalizer(provider.GetRequiredService<IOptions<ObservabilityOptions>>().Value, provider.GetRequiredService<LogRedactor>()));
        services.AddSingleton<IngestionService>();
        services.AddSingleton<AgentViews>();

        services.AddGatewayState(configuration);
        services.AddPlatformMessaging(configuration);
        services.AddStateBacked<IAlertDeduplicator, RedisAlertDeduplicator, InMemoryAlertDeduplicator>();
        services.AddSingleton<ISponsorAlertPublisher, MessagingSponsorAlertPublisher>();
        services.AddIntegrationEventHandler<OnboardingHandler>();

        AddJudge(services, configuration);
        AddReplay(services, configuration);
        services.AddSingleton<OnlineEvaluator>();
        services.AddSingleton<AgentMonitor>();
        services.AddHostedService<MonitorWorker>();
        services.AddHostedService<RetentionWorker>();
        services.AddHostedService<OnlineEvaluationWorker>();

        services.AddHealthChecks();
        services.AddPlatformObservability(configuration, "observability", configureMetrics: metrics => metrics.AddMeter(IngestionService.MeterName, "Platform.Audit"));
        services.Configure<AspNetCoreTraceInstrumentationOptions>(o => o.Filter = context => !context.Request.Path.StartsWithSegments("/v1/traces"));
        return builder;
    }

    /// <summary>
    /// Maps the endpoints.
    /// </summary>
    /// <param name="app">Application.</param>
    /// <returns>The application.</returns>
    public static WebApplication UseObservabilityService(this WebApplication app)
    {
        app.UseRequestDecompression();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/readyz").AllowAnonymous();
        app.MapOtlpEndpoints();
        app.MapTraceEndpoints();
        app.MapAgentEndpoints();
        app.MapRollupEndpoints();
        app.MapFeedbackEndpoints();
        app.MapReplayEndpoints();
        app.MapHealthEndpoints();
        app.MapPlatformOpenApi(app.Configuration);
        return app;
    }

    /// <summary>
    /// The PostgreSQL store, its schema created before the service accepts requests.
    /// </summary>
    private static void AddStore(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(_ => Platform.Connections.PostgresDataSources.Create(configuration.GetConnectionString(ConnectionStringName)
                                                            ?? throw new InvalidOperationException($"ConnectionStrings:{ConnectionStringName} is required.")));
        services.TryAddSingleton<IObservabilityStore>(provider =>
            new PostgresObservabilityStore(provider.GetRequiredService<NpgsqlDataSource>(), configuration[$"{ObservabilityOptions.SectionName}:Schema"] ?? "observability"));
        services.TryAddSingleton<IHealthReportStore>(provider =>
            new PostgresHealthReportStore(provider.GetRequiredService<NpgsqlDataSource>(), configuration[$"{ObservabilityOptions.SectionName}:Schema"] ?? "observability"));
        services.AddHostedService<StoreInitializer>();
    }

    /// <summary>
    /// The registry directory, read with the service's own token (<c>Registry</c> section).
    /// </summary>
    private static void AddDirectory(IServiceCollection services, IConfiguration configuration)
    {
        services.AddRegistryPolicyClient(configuration);
        services.AddHttpClient(RegistryAgentDirectory.ClientName, (provider, client) =>
                client.BaseAddress = new Uri(provider.GetRequiredService<IOptions<RegistryClientOptions>>().Value.BaseUrl.TrimEnd('/') + "/"))
            .AddStandardResilienceHandler();
        services.TryAddSingleton<IAgentDirectory>(provider => new RegistryAgentDirectory(
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(RegistryAgentDirectory.ClientName),
            provider.GetRequiredService<IRegistryTokenSource>(),
            provider.GetRequiredService<TimeProvider>()));
    }

    /// <summary>
    /// JWT bearer from the configured issuer, with the control-plane roles (ADR-0023 decision 7).
    /// </summary>
    private static void AddAuthentication(IServiceCollection services, IConfiguration configuration)
    {
        var auth = configuration.GetSection("Authentication");
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(jwt =>
        {
            jwt.Authority = auth["Authority"];
            jwt.Audience = auth["Audience"];
            jwt.RequireHttpsMetadata = auth.GetValue("RequireHttpsMetadata", true);
            jwt.MapInboundClaims = false;
            jwt.TokenValidationParameters.RoleClaimType = "roles";
        });
        services.AddAuthorizationBuilder()
            .AddPolicy(ObservabilityPolicies.Ingest, p => p.RequireRole(ObservabilityRoles.Ingest, ObservabilityRoles.IngestWorkload))
            .AddPolicy(ObservabilityPolicies.Read, p => p.RequireRole(ObservabilityRoles.Reader, ObservabilityRoles.Operator))
            .AddPolicy(ObservabilityPolicies.Operate, p => p.RequireRole(ObservabilityRoles.Operator))
            .AddPolicy(ObservabilityPolicies.Feedback, p => p.RequireRole(ObservabilityRoles.Feedback, ObservabilityRoles.Reader, ObservabilityRoles.Operator))
            .AddPolicy(ObservabilityPolicies.Export, p => p.RequireRole(ObservabilityRoles.Exporter))
            .AddPolicy(ObservabilityPolicies.ReportHealth, p => p.RequireRole(ObservabilityRoles.HealthReporter))
            .AddPolicy(ObservabilityPolicies.Replay, p => p
                .RequireRole(ObservabilityRoles.Replayer)
                .RequireRole(ObservabilityRoles.ContentReader)
                .RequireRole(ObservabilityRoles.Reader, ObservabilityRoles.Operator));
    }

    /// <summary>
    /// The pinned judge for online evaluation, when <c>Observability:Judge:Gateway</c> is set: reached only through the
    /// LLM gateway on its own key (EV-I03).
    /// </summary>
    private static void AddJudge(IServiceCollection services, IConfiguration configuration)
    {
        var judge = configuration.GetSection($"{ObservabilityOptions.SectionName}:Judge");
        if (judge["Gateway"] is not { Length: > 0 } gateway) return;
        services.AddHttpClient("judge");
        services.AddSingleton<IScorer>(provider => new JudgeScorer(
            provider.GetRequiredService<IHttpClientFactory>().CreateClient("judge"),
            new JudgeOptions
            {
                Gateway = new Uri(gateway),
                Key = File.ReadAllText(judge["KeyFile"] ?? throw new InvalidOperationException("Observability:Judge:KeyFile is required.")).Trim(),
                Model = judge["Model"] ?? throw new InvalidOperationException("Observability:Judge:Model is required."),
                ModelVersion = judge["ModelVersion"] ?? throw new InvalidOperationException("Observability:Judge:ModelVersion is required."),
            },
            Rubric.LoadAll(judge["Rubrics"] ?? throw new InvalidOperationException("Observability:Judge:Rubrics is required."))));
    }

    /// <summary>
    /// Replay targets (<c>Observability:Replay</c>, OB-F15): one HTTP client per configured target, and a per-caller
    /// hourly limit on replays, since each spends model tokens.
    /// </summary>
    private static void AddReplay(IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(ReplayOptions.SectionName);
        var replay = section.Get<ReplayOptions>() ?? new ReplayOptions();
        replay.Validate();
        services.Configure<ReplayOptions>(section);
        foreach (var (name, target) in replay.Targets)
        {
            services.AddHttpClient(TraceReplayer.ClientName(name), client =>
            {
                client.BaseAddress = new Uri(target.BaseUrl);
                client.Timeout = TimeSpan.FromSeconds(target.TimeoutSeconds);
            });
        }

        services.AddSingleton<TraceReplayer>();
        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.AddPolicy(ReplayEndpoints.RateLimitPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.Subject() ?? "anonymous",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = replay.MaxPerHour, Window = TimeSpan.FromHours(1), QueueLimit = 0 }));
        });
    }

    /// <summary>
    /// Creates the store schema at startup.
    /// </summary>
    /// <param name="store">Store.</param>
    private sealed class StoreInitializer(IObservabilityStore store) : IHostedService
    {
        /// <inheritdoc />
        public Task StartAsync(CancellationToken cancellationToken) => store.InitializeAsync(cancellationToken);

        /// <inheritdoc />
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
