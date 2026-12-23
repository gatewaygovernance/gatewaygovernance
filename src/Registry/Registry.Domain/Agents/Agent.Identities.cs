using Registry.Domain.Common;

namespace Registry.Domain.Agents;

/// <summary>
/// The agent's identities (ADR-0012 decision 2): at most one identity that is not disabled per environment, principals
/// unique within the agent, and disabled identities kept for the record so a disabled principal is never registered
/// again as a new, active identity.
/// </summary>
public sealed partial class Agent
{
    /// <summary>
    /// Returns the identity an environment-keyed operation acts on: the environment's identity that is not disabled,
    /// or else its most recent disabled one.
    /// </summary>
    /// <param name="environment">Environment.</param>
    /// <returns>The identity, or <c>null</c> when the agent has none there.</returns>
    public AgentIdentity? IdentityIn(EnvironmentType environment) =>
        Environments.FirstOrDefault(e => e.EnvironmentType == environment && e.State != IdentityState.Disabled)
        ?? Environments.LastOrDefault(e => e.EnvironmentType == environment);

    /// <summary>
    /// Adds, changes, relabels or removes identities: the identity administration path, the only one outside Draft.
    /// Identities added outside Draft start suspended, so they act only once an identity administrator resumes them.
    /// Disabled identities are kept, and per-environment sponsors are not changed here.
    /// </summary>
    /// <param name="environments">The full new set of identities.</param>
    /// <param name="reason">Why (recorded on the lifecycle events).</param>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when anything changed.</returns>
    /// <exception cref="DomainRuleException">When the agent is retiring or retired, or the set breaks an identity rule.</exception>
    public bool ReplaceIdentities(IReadOnlyList<AgentEnvironment> environments, string reason, DateTimeOffset now)
    {
        ThrowIfRetiredOrRetiring();
        var why = Guard.NotBlank(reason, "reason");
        var normalized = NormalizeEnvironments(environments);
        if (SameIdentities(normalized, CurrentEnvironments())) return false;
        DomainRuleException.ThrowIfAny(SponsorOverrideChanges(normalized));

        var initial = LifecycleState == LifecycleState.Draft ? IdentityState.Active : IdentityState.Suspended;
        var added = normalized.Where(e => !Environments.Any(i => i.Is(e))).ToList();
        var removed = Environments.Where(i => !normalized.Any(i.Is)).ToList();
        Environments = BuildIdentities(normalized, initial);
        UpdatedAt = now;
        foreach (var identity in added)
        {
            Record(AgentLifecycleKinds.IdentityCreated, $"{identity.EnvironmentType} identity {identity.IdentityPrincipalId} ({initial.ToString().ToLowerInvariant()}): {why}", now);
        }

        foreach (var identity in removed) Record(AgentLifecycleKinds.IdentityRemoved, $"{identity.EnvironmentType} identity {identity.IdentityPrincipalId}: {why}", now);
        Raise(new AgentStateChanged(Id, LifecycleState, LifecycleState, $"identities changed: {why}", now));
        return true;
    }

    /// <summary>
    /// Changes one identity's state and raises <see cref="AgentStateChanged"/>, so gateways drop the cached policy.
    /// </summary>
    private void ChangeIdentityState(AgentIdentity identity, IdentityState state, string reason, DateTimeOffset now)
    {
        if (LifecycleState == LifecycleState.Retired) throw new DomainRuleException("lifecycle.retired", "A retired agent cannot be changed.");
        if (LifecycleState == LifecycleState.Retiring && state != IdentityState.Disabled)
        {
            throw new DomainRuleException("lifecycle.retiring", "A retiring agent's identities can only be disabled.");
        }

        if (identity.State == IdentityState.Disabled && state != IdentityState.Disabled)
        {
            throw new DomainRuleException("agent.identity_disabled", "A disabled identity cannot be re-enabled; register a new one.");
        }

        if (!identity.SetState(state)) return;
        UpdatedAt = now;
        var detail = $"{identity.EnvironmentType} identity {identity.IdentityPrincipalId} {state.ToString().ToLowerInvariant()}: {Guard.NotBlank(reason, "reason")}";
        Raise(new AgentStateChanged(Id, LifecycleState, LifecycleState, detail, now));
        Record(AgentLifecycleKinds.IdentityStateChanged, detail, now);
    }

    /// <summary>
    /// Trims the registered environments, refuses a principal listed twice or a disabled principal listed under
    /// another environment, and appends the disabled identities the list omits.
    /// </summary>
    private List<AgentEnvironment> NormalizeEnvironments(IEnumerable<AgentEnvironment> environments)
    {
        var normalized = environments
            .Select(e => e with { IdentityPrincipalId = Guard.NotBlank(e.IdentityPrincipalId, "identityPrincipalId"), IdentityProvider = Guard.Optional(e.IdentityProvider), BoundaryTags = TextSets.Normalize(e.Tags) })
            .ToList();
        var violations = normalized.GroupBy(e => e.IdentityPrincipalId, StringComparer.Ordinal).Where(g => g.Count() > 1)
            .Select(g => new GuardViolation("agent.principal_duplicate", $"Identity principal '{g.Key}' is listed more than once."))
            .ToList();

        var disabled = Environments.Where(i => i.State == IdentityState.Disabled).ToList();
        violations.AddRange(disabled
            .Where(i => normalized.Any(e => e.IdentityPrincipalId == i.IdentityPrincipalId && !i.Is(e)))
            .Select(i => new GuardViolation("agent.identity_disabled", $"Identity principal '{i.IdentityPrincipalId}' is disabled and cannot be reused; register a new principal.")));
        DomainRuleException.ThrowIfAny(violations);

        return [.. normalized, .. disabled.Where(i => !normalized.Any(i.Is)).Select(i => i.ToEnvironment())];
    }

    /// <summary>
    /// Builds the identities for a normalized set, keeping each existing identity's state and creating new ones in
    /// <paramref name="initial"/>, after checking that no environment holds two identities that are not disabled.
    /// </summary>
    private List<AgentIdentity> BuildIdentities(IReadOnlyList<AgentEnvironment> normalized, IdentityState initial)
    {
        var violations = normalized
            .Where(e => (Environments.FirstOrDefault(i => i.Is(e))?.State ?? initial) != IdentityState.Disabled)
            .GroupBy(e => e.EnvironmentType)
            .Where(g => g.Count() > 1)
            .Select(g => new GuardViolation("agent.environment_identity_duplicate", $"The {g.Key} environment can hold only one identity that is not disabled."))
            .ToList();
        DomainRuleException.ThrowIfAny(violations);

        return [.. normalized.Select(e => Environments.FirstOrDefault(i => i.Is(e))?.Apply(e) ?? AgentIdentity.From(e, initial))];
    }

    /// <summary>
    /// Returns a violation for each identity whose per-environment sponsor would change outside registration.
    /// </summary>
    private List<GuardViolation> SponsorOverrideChanges(IReadOnlyList<AgentEnvironment> normalized) =>
        [.. normalized
            .Where(e => e.SponsorOverrideId != Environments.FirstOrDefault(i => i.Is(e))?.SponsorOverrideId)
            .Select(e => new GuardViolation("agent.sponsor_override_immutable", $"The {e.EnvironmentType} sponsor is set at registration; a sponsor assigner changes sponsorship."))];

    /// <summary>
    /// Returns the current identities as registrations.
    /// </summary>
    private List<AgentEnvironment> CurrentEnvironments() => [.. Environments.Select(e => e.ToEnvironment())];

    /// <summary>
    /// Compares two identity sets regardless of order (principals are unique within an agent).
    /// </summary>
    private static bool SameIdentities(IReadOnlyList<AgentEnvironment> left, IReadOnlyList<AgentEnvironment> right) =>
        left.Count == right.Count && left.All(e => right.Contains(e));
}
