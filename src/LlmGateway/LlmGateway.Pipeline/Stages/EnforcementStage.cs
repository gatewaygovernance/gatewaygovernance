using LlmGateway.Pipeline.Errors;
using Platform.State.Enforcement;

namespace LlmGateway.Pipeline.Stages;

/// <summary>
/// Honours operator enforcement from the enforcement store both gateways share: deny-all, deny-agent and suspension refuse the call;
/// a throttle is passed to the rate ceilings.
/// </summary>
/// <param name="store">Shared enforcement store.</param>
public sealed class EnforcementStage(IEnforcementStore store) : ILlmStage
{
    /// <summary>Context item holding the agent's enforcement level.</summary>
    public const string LevelItem = "enforcement.level";

    /// <inheritdoc />
    public int Order => StageOrder.Enforcement;

    /// <inheritdoc />
    public async Task InvokeAsync(LlmContext context, LlmDelegate next)
    {
        var action = await store.GetEffectiveAsync(context.RequiredPolicy.AgentId, context.Http.RequestAborted);
        switch (action)
        {
            case { AgentId: null, Level: >= EnforcementLevel.Suspended }:
                throw LlmRejection.Forbidden(LlmReasons.DenyAll, "All agents are currently denied.");
            case { Level: EnforcementLevel.Denied }:
                throw LlmRejection.Forbidden(LlmReasons.AgentDenied, "The agent is denied.");
            case { Level: EnforcementLevel.Suspended }:
                throw LlmRejection.Forbidden(LlmReasons.AgentSuspended, "The agent is suspended.");
        }

        context.Http.Items[LevelItem] = action?.Level ?? EnforcementLevel.Normal;
        await next(context);
    }
}
