using LlmGateway.Budgets;
using LlmGateway.Pipeline.Audit;
using LlmGateway.Pipeline.Budgets;
using LlmGateway.Pipeline.Controls;
using LlmGateway.Pipeline.Credentials;
using LlmGateway.Pipeline.Inspection;
using LlmGateway.Pipeline.Providers;
using LlmGateway.Pipeline.Routing;
using LlmGateway.Pipeline.Stages;
using LlmGateway.Pipeline.Standalone;
using LlmGateway.Pipeline.Telemetry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Alerts;
using Platform.Audit;
using Platform.Controls.Hosting;
using Platform.Controls.Model;
using Platform.Controls.Reporting;
using Platform.Guardrail;
using Platform.Guardrail.Detectors;
using Platform.Guardrail.Safety;
using Platform.Identity;
using Platform.Messaging;
using Platform.Observability;
using Platform.Policy.Client;
using Platform.Policy.Client.Caching;
using Platform.State;
using Platform.State.Enforcement;
using Platform.State.RateLimiting;

namespace LlmGateway.Pipeline;

/// <summary>
/// Registers the LLM gateway pipeline: controls, identity, policy and allowlist sources, routing, the stages, audit
/// and telemetry. Adapters are registered by the host.
/// </summary>
public static class LlmPipelineServiceCollectionExtensions
{
    /// <summary>
    /// Adds the pipeline.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddLlmPipeline(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<LlmGatewayOptions>(configuration.GetSection(LlmGatewayOptions.SectionName));
        services.Configure<LlmIntegrations>(configuration.GetSection(LlmIntegrations.SectionName));
        services.Configure<ProviderSecretOptions>(configuration.GetSection(ProviderSecretOptions.SectionName));
        services.Configure<PolicyCacheOptions>(configuration.GetSection(PolicyCacheOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);

        services.AddPlatformControls(configuration, LlmControls.Component);
        services.AddControl(LlmControls.ModelRoutingControl);
        services.AddControl<WorkloadIdentitySettings>(LlmControls.WorkloadIdentityControl);
        services.AddControl<UninspectableContentSettings>(LlmControls.UninspectableContentControl);
        services.AddControl(LlmControls.ProviderHostedFeaturesControl);
        services.AddControl<TokenClaimSettings>(LlmControls.TokenClaimScreeningControl);
        services.AddControl<PromptInspectionSettings>(LlmControls.PromptInspectionControl);
        services.AddControl<CompletionInspectionSettings>(LlmControls.CompletionInspectionControl);
        services.AddControl<ContentSafetySettings>(LlmControls.ContentSafetyControl);
        services.AddControl(LlmControls.DataClassFitControl);
        services.AddControl(LlmControls.NonProductionRegulatedDataControl);
        services.AddControl<BudgetSettings>(LlmControls.BudgetsControl);
        services.AddControl<RateCeilingSettings>(LlmControls.RateCeilingsControl);
        services.AddSingleton(provider => new ComponentIntegrations(provider.GetRequiredService<IOptions<LlmIntegrations>>().Value.Describe()));

        services.AddPlatformIdentity(configuration);
        services.TryAddSingleton(new DetectorCatalog([]));
        services.AddStateBacked<IEnforcementStore, RedisEnforcementStore, InMemoryEnforcementStore>();
        services.AddStateBacked<IRateLimiter, RedisRateLimiter, InMemoryRateLimiter>();
        services.AddPlatformMessaging(configuration);
        services.AddStateBacked<IAlertDeduplicator, RedisAlertDeduplicator, InMemoryAlertDeduplicator>();
        services.AddSingleton<ISponsorAlertPublisher, MessagingSponsorAlertPublisher>();
        services.AddBudgetStore(configuration);

        services.AddRegistryPolicyClient(configuration);
        services.AddSingleton(provider => new RegistryExceptionVerification(provider.GetRequiredService<IOptions<LlmIntegrations>>().Value.Policy == LlmIntegrations.Registry));
        services.AddSingleton<IControlExceptionVerifier, RegistryExceptionVerifier>();
        services.AddSingleton<FilePolicySource>();
        services.AddSingleton<FileVirtualKeyValidator>();
        services.AddSingleton<IControlsWarningSource, StandaloneWarnings>();
        services.TryAddSingleton<IPolicySource>(provider => UsesFile(provider, i => i.Policy)
            ? provider.GetRequiredService<FilePolicySource>()
            : provider.GetRequiredService<RegistryPolicyClient>());
        services.AddStateBacked<IPolicyCacheStore, RedisPolicyCacheStore, InMemoryPolicyCacheStore>();
        services.TryAddSingleton(new PolicyCacheMetrics(LlmTelemetry.PolicyLookups));
        services.AddSingleton<IPolicyProvider, CachedPolicyProvider>();
        services.AddSingleton<RegistryModelAllowlistSource>();
        services.TryAddSingleton<IModelAllowlistSource>(provider => UsesFile(provider, i => i.Policy)
            ? provider.GetRequiredService<FilePolicySource>()
            : provider.GetRequiredService<RegistryModelAllowlistSource>());
        services.AddSingleton<CachedModelAllowlist>();
        services.AddSingleton<RegistryVirtualKeyValidator>();
        services.TryAddSingleton<IVirtualKeyValidator>(provider => UsesFile(provider, i => i.Credentials)
            ? provider.GetRequiredService<FileVirtualKeyValidator>()
            : new CachedVirtualKeyValidator(provider.GetRequiredService<RegistryVirtualKeyValidator>(), provider.GetRequiredService<TimeProvider>()));

        services.AddLlmInspection(configuration);
        services.AddSingleton<ProviderSecrets>();
        services.AddSingleton<ProviderFailover>();
        services.AddSingleton<ModelProviderRegistry>();
        services.AddSingleton(provider => new BindingCatalogSource(
            configuration,
            provider.GetRequiredService<ModelProviderRegistry>().Names,
            provider.GetRequiredService<IOptions<LlmGatewayOptions>>().Value.AllowInsecureBackends,
            provider.GetRequiredService<ILogger<BindingCatalogSource>>()));
        services.AddSingleton<ModelRouter>();

        services.AddEventSink(configuration, LlmAuditSections.Audit);
        services.AddEventSink(configuration, LlmAuditSections.Siem, siem =>
        {
            siem.FailClosed = false;
            siem.Transport = EventTransportKind.None;
        });
        services.AddSingleton<LlmAuditEvents>();
        services.Configure<TelemetryOptions>(configuration.GetSection(TelemetryOptions.SectionName));
        services.AddSingleton<SubjectPseudonymizer>();
        services.AddSingleton<LlmCallTelemetry>();
        services.AddSingleton<ContentCapture>();
        services.AddSingleton<IControlsReportPublisher, LlmControlsAuditPublisher>();

        services.AddSingleton<ILlmStage, AuditStage>();
        services.AddSingleton<ILlmStage, IdentityStage>();
        services.AddSingleton<ILlmStage, PolicyStage>();
        services.AddSingleton<ILlmStage, EnforcementStage>();
        services.AddSingleton<ILlmStage, ValidationStage>();
        services.AddSingleton<ILlmStage, RoutingStage>();
        services.AddSingleton<ILlmStage, RateLimitStage>();
        services.AddSingleton<ILlmStage, BudgetStage>();
        services.AddSingleton<ILlmStage, PromptInspectionStage>();
        services.AddSingleton<ILlmStage, CompletionInspectionStage>();
        services.AddSingleton<ILlmStage, UpstreamStage>();
        services.AddSingleton(provider => new LlmPipeline(provider.GetServices<ILlmStage>()));
        return services;
    }

    /// <summary>
    /// Returns whether an integration is set to <c>file</c>.
    /// </summary>
    private static bool UsesFile(IServiceProvider provider, Func<LlmIntegrations, string?> setting) =>
        setting(provider.GetRequiredService<IOptions<LlmIntegrations>>().Value) == LlmIntegrations.File;

    /// <summary>
    /// Adds the budget store selected by <c>Integrations:Budgets</c>: PostgreSQL (<c>ConnectionStrings:Budgets</c>,
    /// schema <c>Budgets:Schema</c>) or memory.
    /// </summary>
    private static IServiceCollection AddBudgetStore(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IBudgetStore>(provider =>
        {
            if (provider.GetRequiredService<IOptions<LlmIntegrations>>().Value.Budgets != LlmIntegrations.Postgres) return new InMemoryBudgetStore();
            var connection = configuration.GetConnectionString("Budgets");
            if (string.IsNullOrWhiteSpace(connection)) throw new InvalidOperationException("ConnectionStrings:Budgets is required with Integrations:Budgets: postgres.");
            var schema = configuration["Budgets:Schema"] ?? "llm_gateway";
            if (!System.Text.RegularExpressions.Regex.IsMatch(schema, "^[a-z_][a-z0-9_]{0,62}$")) throw new InvalidOperationException($"Budgets:Schema '{schema}' is not a valid lower-case identifier.");
            return new PostgresBudgetStore(Platform.Connections.PostgresDataSources.Create(connection), schema);
        });
        return services;
    }

    /// <summary>
    /// Adds inspection: the guardrail selected by <c>Integrations:Guardrail</c> (in library mode with the built-in and
    /// configured content-safety rules; in service mode called with the gateway's workload token), the inspection policy
    /// and its validation, content safety, and suppression expiry warnings.
    /// </summary>
    private static IServiceCollection AddLlmInspection(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<LlmInspectionOptions>().Bind(configuration.GetSection(LlmInspectionOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<LlmInspectionOptions>, InspectionOptionsValidator>();
        services.AddSingleton<IControlsWarningSource, ModelSuppressionWarnings>();
        services.AddKeyedSingleton<Azure.Core.TokenCredential>(ServiceGuardrail.ClientName, (_, _) => new Azure.Identity.DefaultAzureCredential());
        services.AddTransient<GuardrailTokenHandler>();
        services.AddHttpClient(ServiceGuardrail.ClientName).AddHttpMessageHandler<GuardrailTokenHandler>();
        services.TryAddSingleton(provider => new GuardrailEngine(
            provider.GetRequiredService<DetectorCatalog>(),
            new NoEntityRecognizer(),
            new GuardrailSettings(InspectionDefaults.Packs, new Dictionary<string, string>(), DefaultAction: "sample"),
            new RuleSafetyClassifier(provider.GetRequiredService<IOptions<LlmInspectionOptions>>().Value.SafetyRules)));
        services.AddSingleton<LibraryGuardrail>();
        services.AddSingleton<ServiceGuardrail>();
        services.TryAddSingleton<IGuardrailClient>(provider =>
            provider.GetRequiredService<IOptions<LlmIntegrations>>().Value.Guardrail == LlmIntegrations.Service
                ? provider.GetRequiredService<ServiceGuardrail>()
                : provider.GetRequiredService<LibraryGuardrail>());
        services.AddSingleton<ContentSafetyPolicy>();
        services.AddSingleton<TextInspector>();
        return services;
    }

    /// <summary>
    /// Adds a pipeline that stops after enforcement, for calls that need only an authenticated, permitted caller.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="key">Service key.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddDiscoveryPipeline(this IServiceCollection services, string key) =>
        services.AddKeyedSingleton(key, (provider, _) => new LlmPipeline(provider.GetServices<ILlmStage>().Where(s => s.Order <= StageOrder.Enforcement)));
}
