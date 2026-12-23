using System.Text.Json;
using Gateway.Core;
using Microsoft.Extensions.Logging;
using Platform.Messaging;
using Platform.State.Enforcement;

namespace Gateway.Policy.Enforcement;

/// <summary>
/// Decorates the enforcement store so every change (admin action or automatic suspension) is published on
/// <c>enforcement-changed</c>, where the registry mirrors it into its audited record (agent-enforcement-levels) and the SIEM picks it up.
/// The change applies locally even if publishing fails; the failure is logged loudly.
/// </summary>
/// <param name="inner">Underlying store.</param>
/// <param name="transport">Message transport.</param>
/// <param name="logger">Logger.</param>
public sealed class PublishingEnforcementStore(
    IEnforcementStore inner,
    IIntegrationEventTransport transport,
    ILogger<PublishingEnforcementStore> logger) : IEnforcementStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <inheritdoc />
    public Task<EnforcementAction?> GetEffectiveAsync(Guid agentId, CancellationToken cancellationToken) =>
        inner.GetEffectiveAsync(agentId, cancellationToken);

    /// <inheritdoc />
    public async Task SetAsync(EnforcementAction action, CancellationToken cancellationToken)
    {
        await inner.SetAsync(action, cancellationToken);
        GatewayTelemetry.EnforcementChanges.Add(1, new KeyValuePair<string, object?>("level", action.AgentId is null ? "deny_all" : action.Level.ToString().ToLowerInvariant()));
        logger.LogWarning(
            "Enforcement changed: agent {AgentId} -> {Level} by {SetBy} ({Reason}), expires {ExpiresAt}.",
            action.AgentId?.ToString() ?? "ALL", action.Level, action.SetBy, action.Reason, action.ExpiresAt);
        try
        {
            await transport.PublishAsync(
                new IntegrationEvent(Guid.NewGuid(), IntegrationTopics.EnforcementChanged, "EnforcementChanged", action.SetAt, JsonSerializer.Serialize(action, Json)),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to publish enforcement change for agent {AgentId}.", action.AgentId);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<EnforcementAction>> ListAsync(CancellationToken cancellationToken) => inner.ListAsync(cancellationToken);
}
