using System.Text.Json;
using Observability.Core.Packs;
using Observability.Core.Storage;
using Platform.Messaging;

namespace Observability.Api.Workers;

/// <summary>
/// Provisions the standard pack when the registry creates an agent's identity (OB-O01). An identity exists before an
/// agent can carry traffic, so the pack is there before the first span. Idempotent: an existing pack is kept.
/// </summary>
/// <param name="store">Store.</param>
/// <param name="clock">Time source.</param>
public sealed class OnboardingHandler(IObservabilityStore store, TimeProvider clock) : IIntegrationEventHandler
{
    /// <summary>Lifecycle kind that provisions a pack.</summary>
    public const string IdentityCreated = "identity.created";

    /// <inheritdoc />
    public string Topic => IntegrationTopics.AgentLifecycle;

    /// <inheritdoc />
    public async Task HandleAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize<LifecyclePayload>(integrationEvent.Payload, JsonSerializerOptions.Web);
        if (payload is not { Kind: IdentityCreated } || payload.AgentId == Guid.Empty) return;
        await store.SavePackAsync(DashboardPack.Standard(payload.AgentId, "onboarding", clock.GetUtcNow()), onlyIfMissing: true, cancellationToken);
    }

    /// <summary>
    /// The fields of a registry lifecycle event this handler reads.
    /// </summary>
    /// <param name="AgentId">Agent.</param>
    /// <param name="Kind">Lifecycle kind.</param>
    private sealed record LifecyclePayload(Guid AgentId, string? Kind);
}
