using System.Text.Json;
using LlmGateway.Pipeline.Controls;
using LlmGateway.Pipeline.Stages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Platform.Audit;
using Platform.Controls.Reporting;

namespace LlmGateway.Pipeline.Audit;

/// <summary>
/// Writes the gateway's effective-controls report to the audit trail and the SIEM as a <c>controls.effective</c>
/// event (ADR-0011 decision 7), at startup and when an exception ends.
/// </summary>
/// <param name="audit">Audit sink.</param>
/// <param name="siem">SIEM sink.</param>
/// <param name="options">Gateway options.</param>
/// <param name="clock">Clock.</param>
public sealed class LlmControlsAuditPublisher(
    [FromKeyedServices(LlmAuditSections.Audit)] EventSink audit,
    [FromKeyedServices(LlmAuditSections.Siem)] EventSink siem,
    IOptions<LlmGatewayOptions> options,
    TimeProvider clock) : IControlsReportPublisher
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public Task PublishAsync(ControlsReport report, string reason, CancellationToken cancellationToken)
    {
        var auditEvent = new AuditEvent
        {
            Timestamp = clock.GetUtcNow(),
            Source = LlmControls.Component,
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
