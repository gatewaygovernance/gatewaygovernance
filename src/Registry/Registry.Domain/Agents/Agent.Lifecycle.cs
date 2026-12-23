using Registry.Domain.Common;
using Registry.Domain.Compliance;

namespace Registry.Domain.Agents;

/// <summary>
/// Agent lifecycle after activation (ADR-0012 decisions 7, 8 and 10): expiry and recertification, sponsor departure,
/// retirement, and the lifecycle events each change records.
/// </summary>
public sealed partial class Agent
{
    /// <summary>Audiences an agent may declare.</summary>
    private static readonly string[] Audiences = ["internal", "partner", "public"];

    /// <summary>Last-seen updates closer together than this are skipped, so busy agents do not flood the audit trail.</summary>
    private static readonly TimeSpan LastSeenGranularity = TimeSpan.FromHours(1);

    /// <summary>When the agent expires (LC-03); renewed by recertification. <c>null</c> when its class never expires.</summary>
    public DateTimeOffset? ExpiresAt { get; private set; }

    /// <summary>When the next recertification is due (SP-05).</summary>
    public DateTimeOffset? RecertificationDueAt { get; private set; }

    /// <summary>When the agent was last recertified.</summary>
    public DateTimeOffset? LastRecertifiedAt { get; private set; }

    /// <summary>When the sponsor left, while no one has been reassigned (SP-03).</summary>
    public DateTimeOffset? SponsorVacantSince { get; private set; }

    /// <summary>Deadline for reassigning the sponsor; the agent is suspended after it.</summary>
    public DateTimeOffset? SponsorReassignmentDueAt { get; private set; }

    /// <summary>When retirement started (LC-02).</summary>
    public DateTimeOffset? RetiringSince { get; private set; }

    /// <summary>Why the agent is being retired.</summary>
    public string? RetirementReason { get; private set; }

    /// <summary>
    /// Returns whether the agent has expired or its recertification is overdue.
    /// </summary>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when lapsed.</returns>
    public bool IsLapsed(DateTimeOffset now) => ExpiresAt <= now || RecertificationDueAt <= now;

    /// <summary>
    /// Returns whether the sponsor reassignment deadline has passed with no one reassigned.
    /// </summary>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when overdue.</returns>
    public bool IsSponsorReassignmentOverdue(DateTimeOffset now) => SponsorVacantSince is not null && SponsorReassignmentDueAt <= now;

    /// <summary>
    /// Schedules expiry and recertification for an active agent that has none, e.g. one registered before ADR-0012, so
    /// the upgrade starts its clock instead of suspending it.
    /// </summary>
    /// <param name="rules">Composed lifecycle timings.</param>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when it was scheduled.</returns>
    public bool ScheduleIfUnscheduled(LifecycleRules rules, DateTimeOffset now)
    {
        if (LifecycleState != LifecycleState.Active || RecertificationDueAt is not null || ExpiresAt is not null) return false;
        Schedule(rules, now);
        if (RecertificationDueAt is null && ExpiresAt is null) return false;
        UpdatedAt = now;
        return true;
    }

    /// <summary>
    /// Records a renewing recertification (renew or reduce): the clock restarts from now.
    /// </summary>
    /// <param name="rules">Composed lifecycle timings.</param>
    /// <param name="detail">Decision summary for the trail.</param>
    /// <param name="now">Current time.</param>
    /// <exception cref="DomainRuleException">When the agent is a draft, retiring or retired.</exception>
    public void Recertify(LifecycleRules rules, string detail, DateTimeOffset now)
    {
        if (LifecycleState is not (LifecycleState.Approved or LifecycleState.Active or LifecycleState.Suspended))
        {
            throw new DomainRuleException("lifecycle.not_recertifiable", $"A {LifecycleState} agent cannot be recertified.");
        }

        LastRecertifiedAt = now;
        Schedule(rules, now);
        UpdatedAt = now;
        Record(AgentLifecycleKinds.Recertified, Guard.NotBlank(detail, "detail"), now);
    }

    /// <summary>
    /// Suspends an active agent for a lifecycle reason (expiry, overdue recertification).
    /// </summary>
    /// <param name="reason">Why.</param>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when it was suspended.</returns>
    public bool SuspendForLifecycle(string reason, DateTimeOffset now)
    {
        if (LifecycleState != LifecycleState.Active) return false;
        ChangeState(LifecycleState.Suspended, reason, now);
        return true;
    }

    /// <summary>
    /// Records that a person left (SP-03). When they sponsor the agent, the reassignment timer starts; when they are a
    /// per-environment sponsor, that override is removed so the agent's sponsor is accountable.
    /// </summary>
    /// <param name="personId">Departed person.</param>
    /// <param name="deadline">When the agent is suspended unless someone is reassigned.</param>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when anything changed.</returns>
    public bool MarkPersonDeparted(Guid personId, DateTimeOffset deadline, DateTimeOffset now)
    {
        if (LifecycleState is LifecycleState.Retired or LifecycleState.Retiring) return false;
        var changed = Environments.Aggregate(false, (any, identity) => identity.ClearSponsorOverride(personId) | any);
        if (SponsorId == personId && SponsorVacantSince is null)
        {
            SponsorVacantSince = now;
            SponsorReassignmentDueAt = deadline;
            Record(AgentLifecycleKinds.SponsorDeparted, $"Sponsor {personId} left; reassign by {deadline:O}.", now);
            changed = true;
        }

        if (changed) UpdatedAt = now;
        return changed;
    }

    /// <summary>
    /// Reassigns the sponsor and clears a departure timer. A suspended agent stays suspended until an approver
    /// reactivates it through the activation guards.
    /// </summary>
    /// <param name="sponsorId">New sponsor (an active person; checked by the caller).</param>
    /// <param name="reason">Why.</param>
    /// <param name="now">Current time.</param>
    /// <exception cref="DomainRuleException">When the agent is retiring or retired.</exception>
    public void ReassignSponsor(Guid sponsorId, string reason, DateTimeOffset now)
    {
        ThrowIfRetiredOrRetiring();
        var previous = SponsorId;
        SponsorId = Guard.NotEmpty(sponsorId, "sponsorId");
        SponsorVacantSince = null;
        SponsorReassignmentDueAt = null;
        UpdatedAt = now;
        Record(AgentLifecycleKinds.SponsorChanged, $"Sponsor {previous} replaced by {sponsorId}: {Guard.NotBlank(reason, "reason")}", now);
    }

    /// <summary>
    /// Suspends the agent and every active identity after the sponsor reassignment deadline passed (SP-03).
    /// </summary>
    /// <param name="now">Current time.</param>
    /// <returns>The identities suspended now, whose credentials the caller revokes.</returns>
    public IReadOnlyList<AgentIdentity> SuspendForVacancy(DateTimeOffset now)
    {
        const string reason = "sponsor departed and was not reassigned in time";
        SuspendForLifecycle(reason, now);
        var suspended = Environments.Where(e => e.State == IdentityState.Active).ToList();
        foreach (var identity in suspended) ChangeIdentityState(identity, IdentityState.Suspended, reason, now);
        return suspended;
    }

    /// <summary>
    /// Starts retirement (LC-02 step 1): the agent becomes <see cref="LifecycleState.Retiring"/>, which the effective
    /// policy treats as not active, so every gateway refuses it on the next call.
    /// </summary>
    /// <param name="reason">Why.</param>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when retirement started now; <c>false</c> when it was already under way.</returns>
    /// <exception cref="DomainRuleException">When the agent is already retired.</exception>
    public bool BeginRetirement(string reason, DateTimeOffset now)
    {
        if (LifecycleState == LifecycleState.Retired) throw new DomainRuleException("lifecycle.retired", "The agent is already retired.");
        if (LifecycleState == LifecycleState.Retiring) return false;
        RetiringSince = now;
        RetirementReason = Guard.NotBlank(reason, "reason");
        ChangeState(LifecycleState.Retiring, RetirementReason, now);
        return true;
    }

    /// <summary>
    /// Disables every identity not yet disabled (LC-02 step 3).
    /// </summary>
    /// <param name="now">Current time.</param>
    /// <returns>The identities disabled now.</returns>
    public IReadOnlyList<AgentIdentity> DisableIdentitiesForRetirement(DateTimeOffset now)
    {
        var disabled = Environments.Where(e => e.State != IdentityState.Disabled).ToList();
        foreach (var identity in disabled) ChangeIdentityState(identity, IdentityState.Disabled, "retirement", now);
        return disabled;
    }

    /// <summary>
    /// Finishes retirement (LC-02 step 4) once every credential revocation is done.
    /// </summary>
    /// <param name="now">Current time.</param>
    /// <exception cref="DomainRuleException">When the agent is not retiring.</exception>
    public void CompleteRetirement(DateTimeOffset now)
    {
        if (LifecycleState != LifecycleState.Retiring) throw new DomainRuleException("lifecycle.not_retiring", "Only a retiring agent can complete retirement.");
        ChangeState(LifecycleState.Retired, "retirement complete", now);
    }

    /// <summary>
    /// Records the outcome of a credential revocation as a lifecycle event (credential revoked, or pending its owner).
    /// </summary>
    /// <param name="environment">Environment of the identity.</param>
    /// <param name="revoked">Whether the credential is revoked.</param>
    /// <param name="detail">What happened.</param>
    /// <param name="now">Current time.</param>
    public void NoteCredentialRevocation(EnvironmentType environment, bool revoked, string detail, DateTimeOffset now) =>
        Record(revoked ? AgentLifecycleKinds.CredentialRevoked : AgentLifecycleKinds.CredentialRevocationPending, $"{environment}: {detail}", now);

    /// <summary>
    /// Records that a gateway key was issued for one of the agent's identities.
    /// </summary>
    /// <param name="environment">Environment of the identity.</param>
    /// <param name="last4">Last four characters of the key.</param>
    /// <param name="expiresAt">Key expiry.</param>
    /// <param name="now">Current time.</param>
    public void NoteCredentialIssued(EnvironmentType environment, string last4, DateTimeOffset expiresAt, DateTimeOffset now) =>
        Record(AgentLifecycleKinds.CredentialIssued, $"{environment}: gateway key …{last4} issued, expires {expiresAt:O}", now);

    /// <summary>
    /// Records that a gateway key could not be issued for one of the agent's identities.
    /// </summary>
    /// <param name="environment">Environment of the identity.</param>
    /// <param name="reason">Rule that refused it (no secrets).</param>
    /// <param name="now">Current time.</param>
    public void NoteCredentialIssueFailed(EnvironmentType environment, string reason, DateTimeOffset now) =>
        Record(AgentLifecycleKinds.CredentialIssueFailed, $"{environment}: gateway key not issued ({reason})", now);

    /// <summary>
    /// Records a class promotion (class-limits) on this enterprise agent and its active application-class successor. The
    /// caller then retires this agent.
    /// </summary>
    /// <param name="successor">The re-registered application-class agent.</param>
    /// <param name="now">Current time.</param>
    /// <exception cref="DomainRuleException">When this is not a live enterprise agent, or the successor is not an active application agent.</exception>
    public void PromoteTo(Agent successor, DateTimeOffset now)
    {
        ThrowIfRetiredOrRetiring();
        if (successor.Id == Id) throw new DomainRuleException("promotion.self", "An agent cannot be promoted to itself.");
        if (Class != AgentClass.Enterprise) throw new DomainRuleException("promotion.not_enterprise", "Only an enterprise agent is promoted; this agent is already application class.");
        if (successor.Class != AgentClass.Application || successor.LifecycleState != LifecycleState.Active)
        {
            throw new DomainRuleException("promotion.successor_not_ready", "The successor must be an active application-class agent, re-registered and re-assessed (class-limits, GV-G12).");
        }

        Record(AgentLifecycleKinds.Promoted, $"promoted to application agent {successor.ExternalKey} ({successor.Id})", now);
        successor.Record(AgentLifecycleKinds.Promoted, $"promoted from enterprise agent {ExternalKey} ({Id})", now);
    }

    /// <summary>
    /// Records that the gateway saw one of the agent's identities, at most once per hour per identity.
    /// </summary>
    /// <param name="principalId">Identity principal.</param>
    /// <param name="seenAt">When it was seen.</param>
    /// <returns><c>true</c> when the last-seen time moved.</returns>
    public bool MarkSeen(string principalId, DateTimeOffset seenAt) =>
        Environments.FirstOrDefault(e => e.IdentityPrincipalId == principalId)?.MarkSeen(seenAt, LastSeenGranularity) ?? false;

    /// <summary>
    /// Sets expiry and recertification from now, per the agent's class.
    /// </summary>
    private void Schedule(LifecycleRules rules, DateTimeOffset now)
    {
        var timings = rules.For(Class);
        ExpiresAt = timings.ExpiresAfterDays is { } expires ? now.AddDays(expires) : null;
        RecertificationDueAt = timings.RecertifyEveryDays is { } recertify ? now.AddDays(recertify) : null;
    }

    /// <summary>
    /// Changes state, raising <see cref="AgentStateChanged"/> (gateways drop the cached policy) and a lifecycle event.
    /// </summary>
    private void ChangeState(LifecycleState target, string? reason, DateTimeOffset now)
    {
        var from = LifecycleState;
        LifecycleState = target;
        UpdatedAt = now;
        Raise(new AgentStateChanged(Id, from, target, reason, now));
        Record(AgentLifecycleKinds.StateChanged, $"{from} to {target}{(reason is null ? string.Empty : $": {reason}")}", now);
    }

    /// <summary>
    /// Raises a lifecycle event for the audit trail and the <c>agent-lifecycle</c> topic.
    /// </summary>
    private void Record(string kind, string detail, DateTimeOffset now) => Raise(new AgentLifecycleEvent(Id, kind, detail, now));

    /// <summary>
    /// Refuses changes to a retired or retiring agent.
    /// </summary>
    private void ThrowIfRetiredOrRetiring()
    {
        if (LifecycleState == LifecycleState.Retired) throw new DomainRuleException("lifecycle.retired", "A retired agent cannot be changed.");
        if (LifecycleState == LifecycleState.Retiring) throw new DomainRuleException("lifecycle.retiring", "A retiring agent cannot be changed.");
    }

    /// <summary>
    /// Validates a declared audience.
    /// </summary>
    private static string? AudienceOf(string? audience)
    {
        if (Guard.Optional(audience) is not { } value) return null;
        var normalized = value.ToLowerInvariant();
        return Audiences.Contains(normalized)
            ? normalized
            : throw new DomainRuleException("agent.audience_invalid", $"Audience '{value}' is not one of {string.Join(", ", Audiences)}.");
    }
}
