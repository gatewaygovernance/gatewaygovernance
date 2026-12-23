using System.Text.Json;
using Gateway.Audit;
using Microsoft.Extensions.DependencyInjection;
using Platform.Audit;
using Platform.Audit.Transports;

namespace Gateway.IntegrationTests.Infrastructure;

/// <summary>
/// Reads what the gateway delivered to its audit and SIEM sinks (in-memory transports in tests).
/// </summary>
/// <param name="services">Gateway service provider.</param>
public sealed class AuditProbe(IServiceProvider services)
{
    /// <summary>The audit sink's transport.</summary>
    public InMemoryEventTransport Audit { get; } = services.GetRequiredKeyedService<InMemoryEventTransport>(GatewayAuditServiceCollectionExtensions.AuditSection);

    /// <summary>The SIEM sink's transport.</summary>
    public InMemoryEventTransport Siem { get; } = services.GetRequiredKeyedService<InMemoryEventTransport>(GatewayAuditServiceCollectionExtensions.SiemSection);

    /// <summary>The audit sink.</summary>
    public EventSink AuditSink { get; } = services.GetRequiredKeyedService<EventSink>(GatewayAuditServiceCollectionExtensions.AuditSection);

    /// <summary>
    /// Waits for the audit event of a tool call.
    /// </summary>
    /// <param name="tool">Tool name.</param>
    /// <returns>The event.</returns>
    public async Task<AuditEvent> ToolCallAsync(string tool)
    {
        Assert.True(await EventProbe.EventuallyAsync(() => Audit.Delivered.Any(e => e.EventType == AuditEventTypes.McpRequest && e.Method == "tools/call" && e.Tool == tool)), $"No audit event for {tool}.");
        return Audit.Delivered.Last(e => e.EventType == AuditEventTypes.McpRequest && e.Method == "tools/call" && e.Tool == tool);
    }

    /// <summary>
    /// Waits for an audit event matching a condition.
    /// </summary>
    /// <param name="match">Condition.</param>
    /// <returns>The event.</returns>
    public async Task<AuditEvent> EventAsync(Func<AuditEvent, bool> match)
    {
        Assert.True(await EventProbe.EventuallyAsync(() => Audit.Delivered.Any(match)), "No matching audit event.");
        return Audit.Delivered.Last(match);
    }

    /// <summary>
    /// The event as it is written to storage.
    /// </summary>
    /// <param name="auditEvent">Event.</param>
    /// <returns>JSON.</returns>
    public static string Json(AuditEvent auditEvent) => JsonSerializer.Serialize(auditEvent, AuditJson.Options);
}
