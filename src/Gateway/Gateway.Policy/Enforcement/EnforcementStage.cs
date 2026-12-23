using Gateway.Core.Errors;
using Gateway.Core.Forwarding;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Platform.State.Enforcement;

namespace Gateway.Policy.Enforcement;

/// <summary>
/// Graduated enforcement (agent-enforcement-levels, EP-01), applied after the agent is identified and before any contract evaluation:
/// a denied or suspended agent (or a global deny-all) is refused regardless of valid tokens or contracts; a throttled
/// agent proceeds with reduced rate ceilings. A refusal also evicts credentials cached for the agent on this replica.
/// </summary>
/// <param name="store">Enforcement store.</param>
/// <param name="credentialCaches">Process-local credential caches to evict on refusal.</param>
public sealed class EnforcementStage(IEnforcementStore store, IEnumerable<IAgentCredentialCache> credentialCaches) : IGatewayStage
{
    /// <summary>Context item holding the agent's enforcement level for later stages.</summary>
    public const string LevelItem = "enforcement.level";

    /// <inheritdoc />
    public int Order => StageOrder.Policy + 10;

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> InvokeAsync(GatewayContext context, GatewayDelegate next)
    {
        var agentId = context.RequiredPolicy.AgentId;
        var action = await store.GetEffectiveAsync(agentId, context.Http.RequestAborted);
        switch (action)
        {
            case { AgentId: null, Level: >= EnforcementLevel.Suspended }:
                Evict(cache => cache.Clear());
                throw GatewayRejection.Forbidden(GatewayReasons.DenyAll, "All agents are currently denied.");
            case { Level: EnforcementLevel.Denied }:
                Evict(cache => cache.EvictAgent(agentId));
                throw GatewayRejection.Forbidden(GatewayReasons.AgentDenied, "The agent is denied.");
            case { Level: EnforcementLevel.Suspended }:
                Evict(cache => cache.EvictAgent(agentId));
                throw GatewayRejection.Forbidden(GatewayReasons.AgentSuspended, "The agent is suspended.");
        }

        context.Items[LevelItem] = action?.Level ?? EnforcementLevel.Normal;
        return await next(context);
    }

    /// <summary>
    /// Applies an eviction to every credential cache.
    /// </summary>
    private void Evict(Action<IAgentCredentialCache> evict)
    {
        foreach (var cache in credentialCaches) evict(cache);
    }
}
