using Gateway.Core;
using Gateway.Core.Controls;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Microsoft.Extensions.Options;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Identity;
using Platform.Identity.Assurance;
using Platform.Identity.Providers;
using Platform.Identity.Sessions;
using Platform.Policy;
using Platform.Policy.Client;

namespace Gateway.Policy;

/// <summary>
/// Resolves the agent's effective policy from the registry (MG-I01) and refuses agents that are unregistered (including
/// a principal from a provider other than the one that vouches for it, ADR-0012), registered for another environment, or not Active, subjects below their persona's assurance (persona-assurance), and sessions
/// past the tier's limit (session-limit). Registry failure propagates as <see cref="PolicyUnavailableException"/> and is
/// answered with 503 (fail closed, RG-N01). With nonprod-data off for the agent, the policy's regulated categories are
/// cleared, so capability views stop hiding regulated tools outside production.
/// </summary>
/// <param name="policies">Policy provider.</param>
/// <param name="options">Gateway options (environment).</param>
/// <param name="controls">The gateway's controls.</param>
/// <param name="providers">Trusted identity providers (for the provider binding).</param>
public sealed class PolicyResolutionStage(IPolicyProvider policies, IOptions<GatewayOptions> options, IControls controls, IdentityProviderRegistry providers) : IGatewayStage
{
    /// <summary>Lifecycle state value for agents allowed to act.</summary>
    public const string ActiveState = "active";

    /// <inheritdoc />
    public int Order => StageOrder.Policy;

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> InvokeAsync(GatewayContext context, GatewayDelegate next)
    {
        var actor = context.RequiredActor;
        var policy = await policies.GetAsync(actor.Subject, context.Http.RequestAborted);
        if (policy is null || !AgentProviderBinding.Binds(policy, actor.ProviderId, providers))
        {
            throw GatewayRejection.Forbidden(GatewayReasons.AgentNotRegistered, "The agent identity is not registered.");
        }

        if (!string.Equals(policy.Environment, options.Value.Environment, StringComparison.OrdinalIgnoreCase))
        {
            throw GatewayRejection.Forbidden(GatewayReasons.EnvironmentMismatch, "The agent identity is registered for a different environment.");
        }

        if (policy.LifecycleState != ActiveState)
        {
            throw GatewayRejection.Forbidden(GatewayReasons.AgentNotActive, "The agent is not active.");
        }

        if (policy.IdentityState is { } identityState && identityState != ActiveState)
        {
            throw GatewayRejection.Forbidden(GatewayReasons.IdentityNotActive, $"The agent's identity in this environment is {identityState}.");
        }

        CheckAssurance(context, policy);
        CheckSessionLimit(context, policy);
        var regulatedDataRule = controls.ModeFor(GatewayControls.NonProductionRegulatedData, policy, DateTimeOffset.UtcNow);
        context.Policy = regulatedDataRule == ControlMode.Off && policy.Compliance is { } compliance
            ? policy with { Compliance = compliance with { RegulatedCategories = [] } }
            : policy;
        return await next(context);
    }

    /// <summary>
    /// session-limit: refuses a session or a person's authentication older than the agent's tier allows.
    /// </summary>
    private void CheckSessionLimit(GatewayContext context, EffectivePolicyDto policy)
    {
        var now = DateTimeOffset.UtcNow;
        if (SessionLimit.Exceeded(policy, context.Subject, context.Session?.CreatedAt, now) is not { } message) return;
        switch (controls.ModeFor(GatewayControls.SessionLimit, policy, now))
        {
            case ControlMode.Off:
                return;
            case ControlMode.Audit:
                ControlAudit.Record(context, GatewayControls.SessionLimit, GatewayReasons.SessionLimitExceeded);
                return;
            default:
                throw GatewayRejection.Forbidden(GatewayReasons.SessionLimitExceeded, message);
        }
    }

    /// <summary>
    /// persona-assurance: refuses a subject below its persona's identity provider or assurance levels, in the mode set for the agent.
    /// </summary>
    private void CheckAssurance(GatewayContext context, EffectivePolicyDto policy)
    {
        if (SubjectAssurance.Check(policy, context.Subject) is not { } shortfall) return;
        switch (controls.ModeFor(GatewayControls.PersonaAssurance, policy, DateTimeOffset.UtcNow))
        {
            case ControlMode.Off:
                return;
            case ControlMode.Audit:
                ControlAudit.Record(context, GatewayControls.PersonaAssurance, shortfall.Reason);
                return;
            default:
                throw GatewayRejection.Forbidden(shortfall.Reason, shortfall.Message);
        }
    }
}
