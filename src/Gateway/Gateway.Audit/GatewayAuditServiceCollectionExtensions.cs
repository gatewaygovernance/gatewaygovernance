using Gateway.Core.Pipeline;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Audit;
using Platform.Controls.Reporting;
using Platform.Observability;

namespace Gateway.Audit;

/// <summary>
/// Registers gateway auditing: the fail-closed audit sink (<c>Audit</c> section, Event Hubs in production), the
/// best-effort SIEM sink (<c>Siem</c> section, disabled unless configured), the audit stage, and the publisher of the
/// effective-controls report.
/// </summary>
public static class GatewayAuditServiceCollectionExtensions
{
    /// <summary>Audit sink section and service key.</summary>
    public const string AuditSection = "Audit";

    /// <summary>SIEM sink section and service key.</summary>
    public const string SiemSection = "Siem";

    /// <summary>
    /// Adds audit services.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddGatewayAudit(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddEventSink(configuration, AuditSection);
        services.AddEventSink(configuration, SiemSection, siem =>
        {
            siem.FailClosed = false;
            siem.Transport = EventTransportKind.None;
        });
        services.AddSingleton<AuditMethodName>();
        services.AddSingleton<GatewayAuditEventFactory>();
        services.Configure<TelemetryOptions>(configuration.GetSection(TelemetryOptions.SectionName));
        services.AddSingleton<SubjectPseudonymizer>();
        services.AddSingleton<CallTelemetry>();
        services.AddSingleton<IGatewayStage, AuditStage>();
        services.AddSingleton<IControlsReportPublisher, ControlsAuditPublisher>();
        return services;
    }
}
