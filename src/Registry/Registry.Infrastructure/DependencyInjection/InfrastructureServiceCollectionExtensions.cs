using Azure.Core;
using Azure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Platform.Audit;
using Platform.Messaging;
using Registry.Infrastructure.Auditing;
using Registry.Infrastructure.AuditPipeline;
using Registry.Infrastructure.Compliance;
using Registry.Infrastructure.Enforcement;
using Registry.Infrastructure.Operations;
using Registry.Infrastructure.Reconciliation;
using Registry.Infrastructure.Outbox;
using Registry.Infrastructure.Persistence;

namespace Registry.Infrastructure.DependencyInjection;

/// <summary>
/// Registers registry infrastructure: database context, compliance rules, audit services and startup tasks.
/// </summary>
public static class InfrastructureServiceCollectionExtensions
{
    /// <summary>Name of the connection string used for the registry database.</summary>
    public const string ConnectionStringName = "Registry";

    /// <summary>
    /// Adds the registry infrastructure services. The compliance context is a singleton built once from configuration.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddRegistryInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IAuditActor, SystemAuditActor>();

        services.AddSingleton(provider =>
        {
            var options = configuration.GetSection(ComplianceProfileOptions.SectionName).Get<ComplianceProfileOptions>() ?? new();
            return ComplianceContextFactory.Create(options, provider.GetRequiredService<IHostEnvironment>().ContentRootPath);
        });

        // One data source for the process: with no password in the connection string, it signs in with the workload identity.
        services.TryAddSingleton(_ => Platform.Connections.PostgresDataSources.Create(configuration.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException($"ConnectionStrings:{ConnectionStringName} is required.")));
        services.AddDbContext<RegistryDbContext>((provider, db) => db.UseNpgsql(provider.GetRequiredService<Npgsql.NpgsqlDataSource>()));
        services.AddScoped<ComplianceProfileSynchronizer>();
        services.AddScoped<AuditChainVerifier>();

        services.AddPlatformMessaging(configuration);
        services.AddHostedService<OutboxDispatcher>();
        services.AddIntegrationEventHandler<EnforcementChangedHandler>();
        services.AddIntegrationEventHandler<ToolManifestMismatchHandler>();
        services.Configure<ReconciliationOptions>(configuration.GetSection(ReconciliationOptions.SectionName));
        services.AddScoped<IDirectoryPrincipalSource, GraphDirectoryPrincipalSource>();
        services.AddScoped<IPersonDirectory, GraphPersonDirectory>();
        services.AddHttpClient<IGatewayStateSource, HttpGatewayStateSource>();
        services.AddHttpClient<IResourceIdentitySource, ResourceGraphIdentitySource>();
        services.AddSingleton<ReconciliationService>();
        services.AddHostedService(provider => provider.GetRequiredService<ReconciliationService>());
        services.AddSingleton<RegistryGauges>();
        services.AddHostedService(provider => provider.GetRequiredService<RegistryGauges>());

        return services.AddRegistryAuditPipeline(configuration);
    }

    /// <summary>
    /// Adds the registry's audit pipeline pieces: trail export, development ingestion and the invocation query store.
    /// Each background service checks its own settings when it starts (configuration is read lazily).
    /// </summary>
    private static IServiceCollection AddRegistryAuditPipeline(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<AuditPipelineOptions>(configuration.GetSection(AuditPipelineOptions.SectionName));
        services.AddEventTransportDependencies(RegistryAuditExporter.TransportName);
        services.AddKeyedSingleton(RegistryAuditExporter.TransportName, (provider, _) =>
        {
            var export = provider.GetRequiredService<IOptions<AuditPipelineOptions>>().Value.Export;
            if (export.Transport != EventTransportKind.None) export.Validate(RegistryAuditExporter.TransportName);
            return AuditServiceCollectionExtensions.CreateTransport(RegistryAuditExporter.TransportName, export, provider);
        });
        services.AddSingleton<RegistryAuditExporter>();
        services.AddHostedService(provider => provider.GetRequiredService<RegistryAuditExporter>());
        services.AddHostedService<InvocationAuditIngestor>();
        services.AddHttpClient<AdxInvocationAuditStore>();
        services.TryAddSingleton<TokenCredential>(_ => new DefaultAzureCredential());
        services.AddScoped<IInvocationAuditStore>(provider =>
            provider.GetRequiredService<IOptions<AuditPipelineOptions>>().Value.QueryStore == AuditQueryStore.Adx
                ? provider.GetRequiredService<AdxInvocationAuditStore>()
                : ActivatorUtilities.CreateInstance<PostgresInvocationAuditStore>(provider));

        return services;
    }
}
