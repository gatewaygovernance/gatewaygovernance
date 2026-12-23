using Platform.Security.Injection;
using Registry.Api.Application.Catalog;
using Registry.Api.Application.Gateway;
using Registry.Api.Application.Import;
using Registry.Api.Application.Lifecycle;
using Registry.Api.Application.Reports;
using Registry.Api.Security;

namespace Registry.Api.Application;

/// <summary>
/// Registers the API's application services (use-case helpers shared by endpoints).
/// </summary>
public static class ApplicationServiceCollectionExtensions
{
    /// <summary>
    /// Adds application services with request scope.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddRegistryApplication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<AgentReferenceValidator>();
        services.AddScoped<AgentRegistrar>();
        services.AddScoped<GuardContextLoader>();
        services.AddScoped<ImportService>();
        services.AddScoped<SummaryReportBuilder>();
        services.AddScoped<CompletenessReportBuilder>();
        services.AddScoped<ExpiringAgreementsQuery>();
        services.AddScoped<OnboardingSlaReportBuilder>();
        services.AddScoped<ComplianceEvidenceReportBuilder>();
        services.AddScoped<StackConformanceReport>();
        services.AddSingleton(new PromptInjectionScanner());
        services.AddSingleton<ToolDescriptionScreen>();
        services.AddScoped<CatalogLookup>();
        services.AddScoped<EffectivePolicyBuilder>();
        services.AddScoped<CallerResolver>();
        services.AddScoped<ApproverSeparation>();
        services.AddLifecycle(configuration);
        return services;
    }
}
