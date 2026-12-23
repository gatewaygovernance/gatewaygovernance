using Registry.Domain.Catalog;
using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Domain.Contracts;

namespace Registry.Domain.BreakGlass;

/// <summary>
/// Emergency (break-glass) access for an agent: time-boxed extra grants opened only after the number of independent
/// approvals the active profiles require (e.g. HIPAA §164.312(a)(2)(ii)). Grants expire automatically, every use is
/// flagged and alerted by the gateway, and the grant cannot be closed without a post-incident review.
/// </summary>
public sealed class BreakGlassGrant : AggregateRoot, IAuditable
{
    /// <summary>Required by EF Core for materialization.</summary>
    private BreakGlassGrant()
    {
    }

    /// <summary>Primary key.</summary>
    public Guid Id { get; private set; }

    /// <summary>Agent receiving emergency access.</summary>
    public Guid AgentId { get; private set; }

    /// <summary>Emergency grants.</summary>
    public List<ContractGrant> Grants { get; private set; } = [];

    /// <summary>Justification.</summary>
    public string Reason { get; private set; } = string.Empty;

    /// <summary>Requester identity.</summary>
    public string RequestedBy { get; private set; } = string.Empty;

    /// <summary>Request time.</summary>
    public DateTimeOffset RequestedAt { get; private set; }

    /// <summary>Requested duration once activated.</summary>
    public int DurationMinutes { get; private set; }

    /// <summary>Distinct approver identities.</summary>
    public List<string> ApprovedBy { get; private set; } = [];

    /// <summary>Current status.</summary>
    public BreakGlassStatus Status { get; private set; }

    /// <summary>Activation time.</summary>
    public DateTimeOffset? ActivatedAt { get; private set; }

    /// <summary>Expiry time (set on activation).</summary>
    public DateTimeOffset? ExpiresAt { get; private set; }

    /// <summary>Who revoked or rejected the grant, and why.</summary>
    public string? ClosedReason { get; private set; }

    /// <summary>Post-incident reviewer.</summary>
    public string? ReviewedBy { get; private set; }

    /// <summary>Post-incident review summary.</summary>
    public string? ReviewSummary { get; private set; }

    /// <summary>Review time.</summary>
    public DateTimeOffset? ReviewedAt { get; private set; }

    /// <summary>Last change time.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Requests emergency access.
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="grants">Emergency grants (validated like contract grants).</param>
    /// <param name="reason">Justification.</param>
    /// <param name="durationMinutes">Requested duration (bounded by the profiles).</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <param name="references">Referenced catalog servers and personas.</param>
    /// <param name="requestedBy">Requester.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The pending grant.</returns>
    /// <exception cref="DomainRuleException">When no active profile permits break-glass, or the request is invalid.</exception>
    public static BreakGlassGrant Request(
        Guid agentId,
        IReadOnlyList<ContractGrant> grants,
        string reason,
        int durationMinutes,
        ComplianceContext compliance,
        GrantReferences references,
        string requestedBy,
        DateTimeOffset now)
    {
        var policy = compliance.BreakGlass
                     ?? throw new DomainRuleException("breakglass.not_permitted", "No active compliance profile defines break-glass access.");
        var grant = new BreakGlassGrant
        {
            Id = Guid.NewGuid(),
            AgentId = Guard.NotEmpty(agentId, "agentId"),
            Grants = [.. GrantValidator.Validate(grants, compliance, references, now)],
            Reason = Guard.NotBlank(reason, "reason"),
            DurationMinutes = Guard.InRange(durationMinutes, 1, policy.MaxDurationMinutes, "durationMinutes"),
            RequestedBy = Guard.NotBlank(requestedBy, "requestedBy"),
            RequestedAt = now,
            Status = BreakGlassStatus.Requested,
            UpdatedAt = now,
        };
        grant.Raise(new BreakGlassChanged(grant.Id, grant.AgentId, grant.Status, now));
        return grant;
    }

    /// <summary>
    /// Records an approval; the grant activates when the required number of distinct approvers is reached.
    /// </summary>
    /// <param name="approverId">Approver (must not be the requester).</param>
    /// <param name="compliance">Active compliance rules (required approvals).</param>
    /// <param name="now">Current time.</param>
    public void Approve(string approverId, ComplianceContext compliance, DateTimeOffset now)
    {
        RequireStatus(BreakGlassStatus.Requested);
        var approver = Guard.NotBlank(approverId, "approverId");
        if (approver == RequestedBy) throw new DomainRuleException("sod.self_approval", "The requester cannot approve their own break-glass request.");
        if (ApprovedBy.Contains(approver)) throw new DomainRuleException("sod.duplicate_approver", "Each approver may approve once.");

        ApprovedBy.Add(approver);
        var required = compliance.BreakGlass?.RequiredApprovals ?? int.MaxValue;
        if (ApprovedBy.Count >= required)
        {
            Status = BreakGlassStatus.Active;
            ActivatedAt = now;
            ExpiresAt = now.AddMinutes(DurationMinutes);
        }

        Touch(now);
    }

    /// <summary>
    /// Revokes a requested or active grant.
    /// </summary>
    /// <param name="actorId">Revoker.</param>
    /// <param name="reason">Reason.</param>
    /// <param name="now">Current time.</param>
    public void Revoke(string actorId, string reason, DateTimeOffset now)
    {
        if (Status is not (BreakGlassStatus.Requested or BreakGlassStatus.Active))
        {
            throw new DomainRuleException("lifecycle.invalid_transition", $"A {Status} break-glass grant cannot be revoked.");
        }

        Status = BreakGlassStatus.Revoked;
        ClosedReason = $"{Guard.NotBlank(actorId, "actorId")}: {Guard.NotBlank(reason, "reason")}";
        if (ExpiresAt is null || ExpiresAt > now) ExpiresAt = now;
        Touch(now);
    }

    /// <summary>
    /// Records the post-incident review (only after the grant has ended, by someone other than the requester).
    /// </summary>
    /// <param name="reviewerId">Reviewer.</param>
    /// <param name="summary">Review summary.</param>
    /// <param name="now">Current time.</param>
    public void RecordReview(string reviewerId, string summary, DateTimeOffset now)
    {
        if (ActivatedAt is null || (ExpiresAt is { } expires && expires > now && Status == BreakGlassStatus.Active))
        {
            throw new DomainRuleException("breakglass.review_premature", "A review is recorded after an activated grant has ended.");
        }

        var reviewer = Guard.NotBlank(reviewerId, "reviewerId");
        if (reviewer == RequestedBy) throw new DomainRuleException("sod.self_review", "The requester cannot review their own emergency access.");

        ReviewedBy = reviewer;
        ReviewSummary = Guard.NotBlank(summary, "summary");
        ReviewedAt = now;
        UpdatedAt = now;
    }

    /// <summary>
    /// Returns whether the grant gives access at the given time.
    /// </summary>
    /// <param name="now">Evaluation time.</param>
    /// <returns><c>true</c> while active and unexpired.</returns>
    public bool IsActiveAt(DateTimeOffset now) => Status == BreakGlassStatus.Active && ExpiresAt > now;

    /// <summary>
    /// Returns whether a post-incident review is outstanding.
    /// </summary>
    /// <param name="now">Evaluation time.</param>
    /// <returns><c>true</c> when the grant was used (activated), has ended, and has no review.</returns>
    public bool RequiresReview(DateTimeOffset now) => ActivatedAt is not null && !IsActiveAt(now) && ReviewedAt is null;

    /// <inheritdoc />
    public object ToAuditSnapshot() => new
    {
        Id, AgentId, Grants, Reason, RequestedBy, DurationMinutes, ApprovedBy, Status, ActivatedAt, ExpiresAt, ClosedReason, ReviewedBy, ReviewedAt,
    };

    /// <summary>
    /// Throws unless the grant is in the expected status.
    /// </summary>
    private void RequireStatus(BreakGlassStatus expected)
    {
        if (Status != expected) throw new DomainRuleException("lifecycle.invalid_transition", $"The break-glass grant is {Status}, not {expected}.");
    }

    /// <summary>
    /// Touches the change time and raises <see cref="BreakGlassChanged"/>.
    /// </summary>
    private void Touch(DateTimeOffset now)
    {
        UpdatedAt = now;
        Raise(new BreakGlassChanged(Id, AgentId, Status, now));
    }
}

/// <summary>
/// Break-glass lifecycle.
/// </summary>
public enum BreakGlassStatus
{
    /// <summary>Awaiting approvals.</summary>
    Requested,

    /// <summary>Approved; access granted until expiry.</summary>
    Active,

    /// <summary>Withdrawn before or during use.</summary>
    Revoked,
}

/// <summary>
/// Raised when a break-glass grant changes; gateways invalidate the agent's cached policy.
/// </summary>
/// <param name="GrantId">Grant id.</param>
/// <param name="AgentId">Agent id.</param>
/// <param name="Status">New status.</param>
/// <param name="OccurredAt">Time of the change.</param>
public sealed record BreakGlassChanged(Guid GrantId, Guid AgentId, BreakGlassStatus Status, DateTimeOffset OccurredAt) : IDomainEvent;
