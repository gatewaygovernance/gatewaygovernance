using System.Text.Json;
using Gateway.Core;
using Gateway.Core.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Platform.Audit;
using Platform.Controls.Reporting;

namespace Gateway.Audit;

/// <summary>
/// Writes the gateway's effective-controls report to the audit trail and the SIEM as a <c>controls.effective</c>
/// event (ADR-0011 decision 7), so what was enforced is provable for any period.
/// </summary>
/// <param name="audit">Audit sink.</param>
/// <param name="siem">SIEM sink.</param>
/// <param name="options">Gateway options (environment).</param>
/// <param name="clock">Clock.</param>
public sealed class ControlsAuditPublisher(
    [FromKeyedServices(GatewayAuditServiceCollectionExtensions.AuditSection)] EventSink audit,
    [FromKeyedServices(GatewayAuditServiceCollectionExtensions.SiemSection)] EventSink siem,
    IOptions<GatewayOptions> options,
    TimeProvider clock) : IControlsReportPublisher
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public Task PublishAsync(ControlsReport report, string reason, CancellationToken cancellationToken)
    {
        var auditEvent = new AuditEvent
        {
            Timestamp = clock.GetUtcNow(),
            Source = GatewayControls.Component,
            EventType = AuditEventTypes.ControlsEffective,
            Decision = AuditDecisions.Allow,
            Reason = reason,
            Environment = options.Value.Environment,
            ComplianceProfiles = report.Profiles,
            After = JsonSerializer.Serialize(report, Json),
        };
        audit.TryRecord(auditEvent);
        siem.TryRecord(auditEvent);
        return Task.CompletedTask;
    }
}
