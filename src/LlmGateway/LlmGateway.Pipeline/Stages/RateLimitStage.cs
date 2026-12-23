using LlmGateway.Pipeline.Budgets;
using LlmGateway.Pipeline.Controls;
using LlmGateway.Pipeline.Errors;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Policy.Client;
using Platform.State.Enforcement;
using Platform.State.RateLimiting;

namespace LlmGateway.Pipeline.Stages;

/// <summary>
/// rate-limits: per-agent ceilings on requests and tokens per minute, plus optional per-persona ceilings for each agent, in
/// the shared sliding-window limiter (Redis, so every replica counts together). Tokens are counted at the worst case before the call. A throttled agent (EP-01) gets a
/// fraction of each ceiling. In audit, or during a shadow period where allowed, a breach is recorded, not refused.
/// </summary>
/// <param name="limiter">Rate limiter.</param>
/// <param name="controls">The gateway's controls.</param>
/// <param name="clock">Clock.</param>
public sealed class RateLimitStage(IRateLimiter limiter, IControls controls, TimeProvider clock) : ILlmStage
{
    /// <inheritdoc />
    public int Order => StageOrder.RateLimit;

    /// <inheritdoc />
    public async Task InvokeAsync(LlmContext context, LlmDelegate next)
    {
        var policy = context.RequiredPolicy;
        var agentMode = controls.ModeFor(LlmControls.RateCeilings, policy, clock.GetUtcNow());
        var modelMode = controls.ModeFor(LlmControls.RateCeilings, ControlTarget.Model(context.RequiredRoute.ModelKey));
        var mode = agentMode < modelMode ? agentMode : modelMode;
        if (mode == ControlMode.Off)
        {
            await next(context);
            return;
        }

        var settings = controls.SettingsFor<RateCeilingSettings>(LlmControls.RateCeilings) ?? new RateCeilingSettings();
        var factor = context.Http.Items[EnforcementStage.LevelItem] is EnforcementLevel.Throttled ? settings.ThrottleFactor : 1.0;
        var requests = Math.Max(1, (int)((policy.AgentCallsPerMinute ?? settings.RequestsPerMinute) * factor));
        var tokens = Math.Max(1, (long)(settings.TokensPerMinute * factor));

        var decision = await limiter.TryAcquireAsync($"llm:req:{policy.AgentId}", requests, 1);
        if (decision.Allowed) decision = await limiter.TryAcquireAsync($"llm:tok:{policy.AgentId}", tokens, WorstCaseTokens(context));
        var persona = context.RequiredCaller.Persona;
        if (decision.Allowed && settings.Personas.TryGetValue(persona, out var ceiling))
        {
            if (ceiling.RequestsPerMinute is { } personaRequests)
            {
                decision = await limiter.TryAcquireAsync($"llm:req:{policy.AgentId}:{persona}", Math.Max(1, (int)(personaRequests * factor)), 1);
            }

            if (decision.Allowed && ceiling.TokensPerMinute is { } personaTokens)
            {
                decision = await limiter.TryAcquireAsync($"llm:tok:{policy.AgentId}:{persona}", Math.Max(1, (long)(personaTokens * factor)), WorstCaseTokens(context));
            }
        }
        if (!decision.Allowed)
        {
            if (mode == ControlMode.Enforce) throw LlmRejection.Limited(LlmReasons.RateLimited, "The agent's rate ceiling was reached.", decision.RetryAfter);
            context.RecordAuditFinding(LlmControls.RateCeilings, LlmReasons.RateLimited);
        }

        await next(context);
    }

    /// <summary>
    /// The most tokens a call can use: estimated input plus the output limit.
    /// </summary>
    /// <param name="context">Call context, with the request parsed and routed.</param>
    /// <returns>Tokens.</returns>
    public static long WorstCaseTokens(LlmContext context) => context.Chat is { } chat
        ? RoutingStage.EstimateInputTokens(chat) + (chat.MaxOutputTokens ?? 0)
        : (context.Embedding?.Inputs.Sum(i => (long)i.Length) ?? 0) / RoutingStage.CharactersPerToken + 1;
}
