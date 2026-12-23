using System.Text.Json;
using Gateway.Core.Forwarding;
using Gateway.Core.Policy;
using Platform.Messaging;
using Platform.Policy.Client.Caching;

namespace Gateway.Policy.Caching;

/// <summary>
/// Invalidates an agent's cached policies when the registry reports a contract or lifecycle change (RG-N02), then
/// signals open subscription streams that the agent's tool list may have changed.
/// </summary>
/// <param name="topic">Topic handled.</param>
/// <param name="store">Policy cache store.</param>
/// <param name="signal">Tool-list change signal.</param>
public abstract class AgentPolicyInvalidationHandler(string topic, IPolicyCacheStore store, IToolListChangeSignal signal) : IIntegrationEventHandler
{
    /// <inheritdoc />
    public string Topic => topic;

    /// <inheritdoc />
    public async Task HandleAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        using var payload = JsonDocument.Parse(integrationEvent.Payload);
        if (payload.RootElement.TryGetProperty("agentId", out var agentId) && agentId.TryGetGuid(out var id))
        {
            await store.InvalidateAgentAsync(id, cancellationToken);
            OnAgentInvalidated(id);
            signal.Notify(id);
        }
        else
        {
            await store.InvalidateAllAsync(cancellationToken);
            OnAgentInvalidated(null);
            signal.Notify(null);
        }
    }

    /// <summary>
    /// Hook for additional per-agent invalidation after the policy cache is cleared.
    /// </summary>
    /// <param name="agentId">Agent, or <c>null</c> for all agents.</param>
    protected virtual void OnAgentInvalidated(Guid? agentId)
    {
    }
}

/// <summary>
/// Handles <c>contract-changed</c>.
/// </summary>
/// <param name="store">Policy cache store.</param>
/// <param name="signal">Tool-list change signal.</param>
public sealed class ContractChangedHandler(IPolicyCacheStore store, IToolListChangeSignal signal)
    : AgentPolicyInvalidationHandler(IntegrationTopics.ContractChanged, store, signal);

/// <summary>
/// Handles <c>agent-state-changed</c> (a suspension takes effect on the next call) and evicts credentials cached for the
/// agent on this replica.
/// </summary>
/// <param name="store">Policy cache store.</param>
/// <param name="signal">Tool-list change signal.</param>
/// <param name="credentialCaches">Process-local credential caches.</param>
public sealed class AgentStateChangedHandler(IPolicyCacheStore store, IToolListChangeSignal signal, IEnumerable<IAgentCredentialCache> credentialCaches)
    : AgentPolicyInvalidationHandler(IntegrationTopics.AgentStateChanged, store, signal)
{
    /// <inheritdoc />
    protected override void OnAgentInvalidated(Guid? agentId)
    {
        foreach (var cache in credentialCaches)
        {
            if (agentId is { } id) cache.EvictAgent(id);
            else cache.Clear();
        }
    }
}

/// <summary>
/// Flushes all cached policies when the catalog changes (servers, tools, forwarding), which is rare and affects many
/// agents, and signals every subscription stream.
/// </summary>
/// <param name="store">Policy cache store.</param>
/// <param name="signal">Tool-list change signal.</param>
public sealed class CatalogChangedHandler(IPolicyCacheStore store, IToolListChangeSignal signal) : IIntegrationEventHandler
{
    /// <inheritdoc />
    public string Topic => IntegrationTopics.CatalogChanged;

    /// <inheritdoc />
    public async Task HandleAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        await store.InvalidateAllAsync(cancellationToken);
        signal.Notify(null);
    }
}
