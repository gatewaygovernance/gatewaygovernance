using Gateway.Core;
using Gateway.Core.Controls;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Policy;
using Gateway.Policy.Enforcement;
using Microsoft.Extensions.Options;
using Platform.Alerts;
using Platform.Controls;
using Platform.State.Enforcement;
using Platform.State.RateLimiting;

namespace Gateway.RateLimiting;

/// <summary>
/// Per-agent and per-capability rate ceilings for tool calls, prompt retrievals and resource reads (rate-limits, SC-5).
/// Requests that target no capability (<c>initialize</c>, the list methods, <c>ping</c>) have their own agent-wide
/// ceiling, so a loop of them cannot flood session state or the backends.
/// Ceilings come from the access contract (or defaults) and shrink while the agent is throttled. A breach returns 429 with Retry-After and alerts the sponsor;
/// repeated breaches auto-suspend the agent.
/// </summary>
/// <param name="limiter">Rate limiter.</param>
/// <param name="enforcement">Enforcement store (for auto-suspend).</param>
/// <param name="alerts">Sponsor alert publisher.</param>
/// <param name="options">Rate limit options.</param>
/// <param name="controls">The gateway's controls (rate-limits mode and shadow periods).</param>
/// <param name="clock">Time source.</param>
public sealed class RateLimitStage(
    IRateLimiter limiter,
    IEnforcementStore enforcement,
    ISponsorAlertPublisher alerts,
    IOptions<RateLimitOptions> options,
    IControls controls,
    TimeProvider clock) : IGatewayStage
{
    /// <summary>Actor recorded on automatic suspensions.</summary>
    public const string AutoSuspendActor = "rate-limiter";

    /// <inheritdoc />
    public int Order => StageOrder.RateLimiting;

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> InvokeAsync(GatewayContext context, GatewayDelegate next)
    {
        var capability = ResolvedCapability.Of(context);
        if (context.Policy is not { } policy) return await next(context);

        var settings = options.Value;
        var throttled = context.Items.TryGetValue(EnforcementStage.LevelItem, out var level) && level is EnforcementLevel.Throttled;

        // An EP-01 throttle is an operator's enforcement decision: neither shadow nor audit mode relaxes it.
        bool Shadowed() => !throttled && ShadowMode.TryRecord(context, controls, GatewayControls.RateLimits, clock.GetUtcNow(), GatewayReasons.RateLimited);

        var agentCeiling = settings.Effective(policy.AgentCallsPerMinute ?? settings.DefaultAgentCallsPerMinute, throttled);
        var agentDecision = await limiter.TryAcquireAsync(capability is null ? $"{policy.AgentId}:protocol" : policy.AgentId.ToString(), agentCeiling);
        if (!agentDecision.Allowed && !Shadowed())
        {
            await BreachAsync(context, capability is null ? "protocol" : "agent", agentDecision, agentCeiling);
        }

        if (capability is null) return await next(context);

        var capabilityCeiling = settings.Effective(capability.Grant.CallsPerMinute ?? settings.DefaultToolCallsPerMinute, throttled);
        var capabilityDecision = await limiter.TryAcquireAsync(capability.RateKey(policy.AgentId), capabilityCeiling);
        if (!capabilityDecision.Allowed && !Shadowed())
        {
            await BreachAsync(context, capability.ExposedName, capabilityDecision, capabilityCeiling);
        }

        return await next(context);
    }

    /// <summary>
    /// Handles a breach: alert, maybe auto-suspend, then refuse with 429.
    /// </summary>
    private async Task BreachAsync(GatewayContext context, string scope, RateDecision decision, int ceiling)
    {
        var settings = options.Value;
        var policy = context.RequiredPolicy;
        var now = clock.GetUtcNow();
        var cancellation = context.Http.RequestAborted;

        await alerts.PublishAsync(
            SponsorAlert.For(policy, "rate_limit_breach", AlertSeverity.Warn, $"{scope}: {decision.Observed}/min over ceiling {ceiling}/min", context.TraceId, now),
            cancellation);

        if (settings.AutoSuspendAfterBreaches > 0
            && await limiter.RecordBreachAsync(policy.AgentId.ToString(), settings.BreachWindow) >= settings.AutoSuspendAfterBreaches)
        {
            await enforcement.SetAsync(
                new EnforcementAction(policy.AgentId, EnforcementLevel.Suspended, "Repeated rate-ceiling breaches", AutoSuspendActor, now, now + settings.AutoSuspendDuration),
                cancellation);
            await alerts.PublishAsync(
                SponsorAlert.For(policy, "agent_auto_suspended", AlertSeverity.Critical, $"suspended for {settings.AutoSuspendDuration.TotalMinutes} minutes", context.TraceId, now),
                cancellation);
        }

        throw new GatewayRejection(429, GatewayErrorCodes.RateLimited, GatewayReasons.RateLimited, $"Rate ceiling exceeded for {scope}.")
        {
            RetryAfter = decision.RetryAfter,
        };
    }
}
