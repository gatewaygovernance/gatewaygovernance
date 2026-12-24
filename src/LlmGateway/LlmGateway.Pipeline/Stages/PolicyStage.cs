using LlmGateway.Pipeline.Controls;
using LlmGateway.Pipeline.Errors;
using Microsoft.Extensions.Options;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Identity;
using Platform.Identity.Assurance;
using Platform.Identity.Providers;
using Platform.Identity.Sessions;
using Platform.Policy.Client;

namespace LlmGateway.Pipeline.Stages;

/// <summary>
/// Loads the agent's effective policy and refuses agents that are unregistered, registered for another environment,
/// or not Active (as the MCP gateway does). A workload token must come from the provider that vouches for the
/// principal (ADR-0012); a virtual key's principal is the registry's own, bound to its agent. A virtual key must belong to the agent the policy names. Agents at or
/// above workload-identity's tier must use workload identity, and a subject must meet its persona's assurance (persona-assurance) and the
/// tier's session limit (session-limit). A policy source failure fails closed.
/// </summary>
/// <param name="policies">Policy provider.</param>
/// <param name="controls">The gateway's controls.</param>
/// <param name="options">Gateway options.</param>
/// <param name="clock">Clock.</param>
/// <param name="providers">Trusted identity providers (for the provider binding).</param>
public sealed class PolicyStage(IPolicyProvider policies, IControls controls, IOptions<LlmGatewayOptions> options, TimeProvider clock, IdentityProviderRegistry providers) : ILlmStage
{
    /// <summary>Lifecycle and identity state of agents allowed to act.</summary>
    public const string ActiveState = "active";

    /// <inheritdoc />
    public int Order => StageOrder.Policy;

    /// <inheritdoc />
    public async Task InvokeAsync(LlmContext context, LlmDelegate next)
    {
        var caller = context.RequiredCaller;
        Platform.Policy.EffectivePolicyDto? policy;
        try
        {
            policy = await policies.GetAsync(caller.Principal, context.Http.RequestAborted);
        }
        catch (PolicyUnavailableException)
        {
            throw LlmRejection.Unavailable(LlmReasons.PolicyUnavailable, "Policy is temporarily unavailable.");
        }

        if (policy is null || !VouchedFor(caller, policy)) throw LlmRejection.Forbidden(LlmReasons.AgentNotRegistered, "The agent identity is not registered.");
        if (!string.Equals(policy.Environment, options.Value.Environment, StringComparison.OrdinalIgnoreCase))
        {
            throw LlmRejection.Forbidden(LlmReasons.EnvironmentMismatch, "The agent identity is registered for a different environment.");
        }

        if (policy.LifecycleState != ActiveState) throw LlmRejection.Forbidden(LlmReasons.AgentNotActive, "The agent is not active.");
        if (policy.IdentityState is { } identityState && identityState != ActiveState)
        {
            throw LlmRejection.Forbidden(LlmReasons.IdentityNotActive, $"The agent's identity in this environment is {identityState}.");
        }

        if (caller.KeyAgentId is { } keyAgent && keyAgent != policy.AgentId)
        {
            throw LlmRejection.Unauthorized(LlmReasons.CredentialInvalid, "The virtual key does not belong to this agent.");
        }

        context.Policy = policy;
        RequireWorkloadIdentity(context);
        CheckAssurance(context);
        CheckSessionLimit(context);
        await next(context);
    }

    /// <summary>
    /// Whether the policy belongs to the caller: a workload token from the vouching provider, or a virtual key, whose
    /// principal the registry itself resolved (and whose agent is checked against the policy's).
    /// </summary>
    private bool VouchedFor(LlmCaller caller, Platform.Policy.EffectivePolicyDto policy) =>
        caller.CredentialKind == CredentialKinds.VirtualKey || AgentProviderBinding.Binds(policy, caller.Provider, providers);

    /// <summary>
    /// session-limit: refuses a person's authentication older than the agent's tier allows.
    /// </summary>
    private void CheckSessionLimit(LlmContext context)
    {
        var now = clock.GetUtcNow();
        if (SessionLimit.Exceeded(context.RequiredPolicy, context.RequiredCaller.Subject, null, now) is not { } message) return;
        switch (controls.ModeFor(LlmControls.SessionLimit, context.RequiredPolicy, now))
        {
            case ControlMode.Off:
                return;
            case ControlMode.Audit:
                context.RecordAuditFinding(LlmControls.SessionLimit, LlmReasons.SessionLimitExceeded);
                return;
            default:
                throw LlmRejection.Forbidden(LlmReasons.SessionLimitExceeded, message);
        }
    }

    /// <summary>
    /// persona-assurance: refuses a subject below its persona's identity provider or assurance levels, in the mode set for the agent.
    /// </summary>
    private void CheckAssurance(LlmContext context)
    {
        if (SubjectAssurance.Check(context.RequiredPolicy, context.RequiredCaller.Subject) is not { } shortfall) return;
        switch (controls.ModeFor(LlmControls.PersonaAssurance, context.RequiredPolicy, clock.GetUtcNow()))
        {
            case ControlMode.Off:
                return;
            case ControlMode.Audit:
                context.RecordAuditFinding(LlmControls.PersonaAssurance, shortfall.Reason);
                return;
            default:
                throw LlmRejection.Forbidden(shortfall.Reason, shortfall.Message);
        }
    }

    /// <summary>
    /// workload-identity: a virtual key is a bearer secret that lives up to 90 days, so agents at high tiers must use workload
    /// identity. An agent without a tier is treated as high tier.
    /// </summary>
    private void RequireWorkloadIdentity(LlmContext context)
    {
        if (context.RequiredCaller.CredentialKind != CredentialKinds.VirtualKey) return;

        var policy = context.RequiredPolicy;
        var minimum = controls.SettingsFor<WorkloadIdentitySettings>(LlmControls.WorkloadIdentity)?.MinimumTier ?? new WorkloadIdentitySettings().MinimumTier;
        if ((policy.RiskTier ?? int.MaxValue) < minimum) return;

        switch (controls.ModeFor(LlmControls.WorkloadIdentity, policy, clock.GetUtcNow()))
        {
            case ControlMode.Off:
                return;
            case ControlMode.Audit:
                context.RecordAuditFinding(LlmControls.WorkloadIdentity, LlmReasons.WorkloadIdentityRequired);
                return;
            default:
                throw LlmRejection.Forbidden(LlmReasons.WorkloadIdentityRequired, $"Agents at tier {minimum} and above must use workload identity, not a virtual key.");
        }
    }
}
