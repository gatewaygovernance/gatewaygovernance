using Registry.Domain.Agents;
using Registry.Domain.Catalog;
using Registry.Domain.Common;
using Registry.Domain.Compliance;

namespace Registry.Domain.Contracts;

/// <summary>
/// A versioned, machine-readable access contract (RG-02): the only source both gateways enforce from. Each version
/// passes submit, compliance review and approval by three different people (SP-06), and its grants are frozen once
/// submitted. History is immutable: changes produce a new version.
/// </summary>
public sealed class AccessContract : AggregateRoot, IAuditable
{
    /// <summary>Required by EF Core for materialization.</summary>
    private AccessContract()
    {
    }

    /// <summary>Primary key.</summary>
    public Guid Id { get; private set; }

    /// <summary>Governed agent.</summary>
    public Guid AgentId { get; private set; }

    /// <summary>Monotonic version per agent.</summary>
    public int Version { get; private set; }

    /// <summary>Workflow status.</summary>
    public ContractStatus Status { get; private set; }

    /// <summary>Start of the enforceable window.</summary>
    public DateTimeOffset EffectiveFrom { get; private set; }

    /// <summary>End of the enforceable window, or <c>null</c>.</summary>
    public DateTimeOffset? ExpiresAt { get; private set; }

    /// <summary>Agent-wide rate ceiling.</summary>
    public int? AgentCallsPerMinute { get; private set; }

    /// <summary>
    /// End of the migration shadow period (plan item 7.2), if any: until then gateways log contract-authorization and
    /// rate-limit denials for this agent instead of enforcing them. At most <see cref="MaxShadowDays"/> after the
    /// contract takes effect; identity, enforcement, inspection and audit are never shadowed.
    /// </summary>
    public DateTimeOffset? ShadowUntil { get; private set; }

    /// <summary>Longest shadow period a contract may request.</summary>
    public const int MaxShadowDays = 14;

    /// <summary>Grants.</summary>
    public List<ContractGrant> Grants { get; private set; } = [];

    /// <summary>Spend and usage ceilings (ADR-0016).</summary>
    public List<ContractBudget> Budgets { get; private set; } = [];

    /// <summary>Where each persona's tasks go when the agent hands off to a person (ADR-0021, AR-F11, AR-F12).</summary>
    public List<ContractHandoffRoute> HandoffRoutes { get; private set; } = [];

    /// <summary>Who submitted the version for review.</summary>
    public string? SubmittedBy { get; private set; }

    /// <summary>Who performed the compliance review.</summary>
    public string? ReviewedBy { get; private set; }

    /// <summary>Who approved.</summary>
    public string? ApprovedBy { get; private set; }

    /// <summary>Immutable approval chain.</summary>
    public List<WorkflowStep> History { get; private set; } = [];

    /// <summary>Creation time.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Last change time.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Creates a draft version.
    /// </summary>
    /// <param name="agentId">Governed agent.</param>
    /// <param name="version">Next version number for the agent.</param>
    /// <param name="terms">Contract content.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <param name="references">Referenced catalog servers and personas.</param>
    /// <param name="agentCategories">Categories the agent declares; grants may not reach other regulated categories.</param>
    /// <param name="actorId">Author.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The draft.</returns>
    public static AccessContract Draft(
        Guid agentId,
        int version,
        ContractTerms terms,
        ComplianceContext compliance,
        GrantReferences references,
        IReadOnlyCollection<string> agentCategories,
        string actorId,
        DateTimeOffset now)
    {
        var contract = new AccessContract
        {
            Id = Guid.NewGuid(),
            AgentId = Guard.NotEmpty(agentId, "agentId"),
            Version = Guard.InRange(version, 1, int.MaxValue, "version"),
            Status = ContractStatus.Draft,
            CreatedAt = now,
        };
        contract.ApplyTerms(terms, compliance, references, agentCategories, now);
        contract.Record(actorId, "created", null, now);
        return contract;
    }

    /// <summary>
    /// Replaces the terms of a draft.
    /// </summary>
    /// <param name="terms">New content.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <param name="references">Referenced catalog servers and personas.</param>
    /// <param name="agentCategories">Categories the agent declares; grants may not reach other regulated categories.</param>
    /// <param name="actorId">Editor.</param>
    /// <param name="now">Current time.</param>
    public void UpdateDraft(ContractTerms terms, ComplianceContext compliance, GrantReferences references, IReadOnlyCollection<string> agentCategories, string actorId, DateTimeOffset now)
    {
        RequireStatus(ContractStatus.Draft, "edit");
        ApplyTerms(terms, compliance, references, agentCategories, now);
        Record(actorId, "updated", null, now);
    }

    /// <summary>
    /// Submits the draft for compliance review; grants are frozen from now on.
    /// </summary>
    /// <param name="actorId">Submitter.</param>
    /// <param name="now">Current time.</param>
    public void Submit(string actorId, DateTimeOffset now)
    {
        RequireStatus(ContractStatus.Draft, "submit");
        SubmittedBy = Guard.NotBlank(actorId, "actorId");
        Transition(ContractStatus.PendingReview, actorId, "submitted", null, now);
    }

    /// <summary>
    /// Records the compliance review outcome. The reviewer must not be the submitter.
    /// </summary>
    /// <param name="actorId">Reviewer.</param>
    /// <param name="accept">Whether the review passed.</param>
    /// <param name="comment">Review comment (required when rejecting).</param>
    /// <param name="now">Current time.</param>
    public void Review(string actorId, bool accept, string? comment, DateTimeOffset now)
    {
        RequireStatus(ContractStatus.PendingReview, "review");
        RequireDistinct(actorId, "sod.reviewer_is_submitter", "The reviewer cannot be the submitter.", SubmittedBy);
        if (!accept) Guard.NotBlank(comment, "comment");

        ReviewedBy = actorId;
        Transition(accept ? ContractStatus.Reviewed : ContractStatus.Rejected, actorId, accept ? "reviewed" : "rejected", comment, now);
    }

    /// <summary>
    /// Approves a reviewed version. The approver must differ from both the submitter and the reviewer.
    /// </summary>
    /// <param name="actorId">Approver.</param>
    /// <param name="comment">Optional comment.</param>
    /// <param name="now">Current time.</param>
    public void Approve(string actorId, string? comment, DateTimeOffset now)
    {
        RequireStatus(ContractStatus.Reviewed, "approve");
        RequireDistinct(actorId, "sod.approver_not_independent", "The approver must differ from the submitter and the reviewer.", SubmittedBy, ReviewedBy);

        ApprovedBy = actorId;
        Transition(ContractStatus.Approved, actorId, "approved", comment, now);
    }

    /// <summary>
    /// Rejects a reviewed version at the approval step.
    /// </summary>
    /// <param name="actorId">Approver.</param>
    /// <param name="comment">Reason (required).</param>
    /// <param name="now">Current time.</param>
    public void RejectApproval(string actorId, string comment, DateTimeOffset now)
    {
        RequireStatus(ContractStatus.Reviewed, "reject");
        RequireDistinct(actorId, "sod.approver_not_independent", "The approver must differ from the submitter and the reviewer.", SubmittedBy, ReviewedBy);
        Transition(ContractStatus.Rejected, actorId, "rejected", Guard.NotBlank(comment, "comment"), now);
    }

    /// <summary>
    /// Revokes the version; it is never enforceable again.
    /// </summary>
    /// <param name="actorId">Revoker.</param>
    /// <param name="reason">Reason (required).</param>
    /// <param name="now">Current time.</param>
    public void Revoke(string actorId, string reason, DateTimeOffset now)
    {
        if (Status is ContractStatus.Rejected or ContractStatus.Revoked)
        {
            throw new DomainRuleException("lifecycle.invalid_transition", $"A {Status} contract cannot be revoked.");
        }

        Transition(ContractStatus.Revoked, actorId, "revoked", Guard.NotBlank(reason, "reason"), now);
    }

    /// <summary>
    /// Returns whether this version is enforceable at the given time (approved and inside its window).
    /// </summary>
    /// <param name="now">Evaluation time.</param>
    /// <returns><c>true</c> when enforceable.</returns>
    public bool IsEnforceableAt(DateTimeOffset now) =>
        Status == ContractStatus.Approved && EffectiveFrom <= now && (ExpiresAt is null || now < ExpiresAt);

    /// <inheritdoc />
    public object ToAuditSnapshot() => new
    {
        Id, AgentId, Version, Status, EffectiveFrom, ExpiresAt, AgentCallsPerMinute, ShadowUntil, Grants, Budgets, HandoffRoutes, SubmittedBy, ReviewedBy, ApprovedBy,
    };

    /// <summary>
    /// Validates and assigns terms.
    /// </summary>
    private void ApplyTerms(ContractTerms terms, ComplianceContext compliance, GrantReferences references, IReadOnlyCollection<string> agentCategories, DateTimeOffset now)
    {
        if (terms.ExpiresAt is { } expires && expires <= terms.EffectiveFrom)
        {
            throw new DomainRuleException("contract.window_invalid", "A contract must expire after it takes effect.");
        }

        if (terms.AgentCallsPerMinute is < 1)
        {
            throw new DomainRuleException("contract.rate_invalid", "The agent rate ceiling must allow at least one call per minute.");
        }

        if (terms.ShadowUntil is { } shadow && (shadow <= terms.EffectiveFrom || shadow > terms.EffectiveFrom.AddDays(MaxShadowDays)))
        {
            throw new DomainRuleException("contract.shadow_invalid", $"A shadow period must end after the contract takes effect and within {MaxShadowDays} days of it.");
        }

        var grants = GrantValidator.Validate(terms.Grants, compliance, references, now);
        DomainRuleException.ThrowIfAny(GrantValidator.UndeclaredCategories(grants, agentCategories, compliance));
        Grants = [.. grants];
        Budgets = ContractBudget.Normalize(terms.Budgets);
        var unknown = Budgets.Select(b => b.Persona).OfType<string>().Except(Grants.Select(g => g.Persona), StringComparer.Ordinal).ToList();
        if (unknown.Count > 0) throw new DomainRuleException("contract.budget_persona_unknown", $"Budgets name personas the contract does not grant: {string.Join(", ", unknown)}.");
        HandoffRoutes = ContractHandoffRoute.Normalize(terms.HandoffRoutes, [.. Grants.Select(g => g.Persona).Distinct(StringComparer.Ordinal)]);
        EffectiveFrom = terms.EffectiveFrom;
        ExpiresAt = terms.ExpiresAt;
        AgentCallsPerMinute = terms.AgentCallsPerMinute;
        ShadowUntil = terms.ShadowUntil;
    }

    /// <summary>
    /// Changes status, records the step and raises <see cref="ContractChanged"/>.
    /// </summary>
    private void Transition(ContractStatus target, string actorId, string action, string? comment, DateTimeOffset now)
    {
        Status = target;
        Record(actorId, action, comment, now);
        Raise(new ContractChanged(Id, AgentId, Version, Status, now));
        if (target is ContractStatus.Approved or ContractStatus.Revoked)
        {
            Raise(new AgentLifecycleEvent(AgentId, AgentLifecycleKinds.ScopeChanged, $"Contract v{Version} {target.ToString().ToLowerInvariant()}.", now));
        }
    }

    /// <summary>
    /// Appends a workflow step and touches the change time.
    /// </summary>
    private void Record(string actorId, string action, string? comment, DateTimeOffset now)
    {
        History.Add(new WorkflowStep(Guard.NotBlank(actorId, "actorId"), action, now, Guard.Optional(comment)));
        UpdatedAt = now;
    }

    /// <summary>
    /// Throws unless the contract is in the expected status.
    /// </summary>
    private void RequireStatus(ContractStatus expected, string operation)
    {
        if (Status != expected)
        {
            throw new DomainRuleException("lifecycle.invalid_transition", $"Cannot {operation} a contract in {Status}; it must be {expected}.");
        }
    }

    /// <summary>
    /// Throws when the actor equals any of the given prior actors (separation of duties).
    /// </summary>
    private static void RequireDistinct(string actorId, string code, string message, params string?[] priorActors)
    {
        if (priorActors.Contains(Guard.NotBlank(actorId, "actorId")))
        {
            throw new DomainRuleException(code, message);
        }
    }
}
