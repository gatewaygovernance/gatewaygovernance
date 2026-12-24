using System.Text.Json;
using Microsoft.Extensions.Logging;
using Platform.Messaging;

namespace Platform.Alerts;

/// <summary>
/// Publishes sponsor alerts to the <c>sponsor-alerts</c> topic (rate-limits), at most once per agent and kind per window.
/// Alerting failures are logged and never fail the agent's call.
/// </summary>
/// <param name="transport">Message transport.</param>
/// <param name="deduplicator">Alert de-duplicator.</param>
/// <param name="logger">Logger.</param>
public sealed class MessagingSponsorAlertPublisher(
    IIntegrationEventTransport transport,
    IAlertDeduplicator deduplicator,
    ILogger<MessagingSponsorAlertPublisher> logger) : ISponsorAlertPublisher
{
    /// <summary>Suppression window per agent and alert kind.</summary>
    public static readonly TimeSpan DedupWindow = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public async Task PublishAsync(SponsorAlert alert, CancellationToken cancellationToken)
    {
        try
        {
            if (!await deduplicator.TryClaimAsync($"{alert.AgentId}:{alert.Kind}", DedupWindow)) return;

            await transport.PublishAsync(
                new IntegrationEvent(Guid.NewGuid(), IntegrationTopics.SponsorAlerts, nameof(SponsorAlert), alert.OccurredAt, JsonSerializer.Serialize(alert, Json)),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to publish {Kind} alert for agent {AgentId}.", alert.Kind, alert.AgentId);
        }
    }
}
