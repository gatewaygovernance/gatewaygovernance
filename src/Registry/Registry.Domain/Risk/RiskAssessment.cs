using Registry.Domain.Common;
using Registry.Domain.Compliance;

namespace Registry.Domain.Risk;

/// <summary>
/// A risk-tier assessment of an agent (RG-F06) and the approvals recorded against it. Separation of duties is enforced:
/// the assessor cannot approve, and each approver may approve only once.
/// </summary>
public sealed class RiskAssessment : IAuditable
{
    /// <summary>Required by EF Core for materialization.</summary>
    private RiskAssessment()
    {
    }

    /// <summary>
    /// Records a new assessment.
    /// </summary>
    /// <param name="agentId">Assessed agent.</param>
    /// <param name="tier">Assessed risk tier 1-4.</param>
    /// <param name="assessorId">Identity of the assessor.</param>
    /// <param name="summary">Assessment summary.</param>
    /// <param name="evidenceReference">Pointer to supporting evidence.</param>
    /// <param name="now">Current time.</param>
    public RiskAssessment(Guid agentId, int tier, string assessorId, string summary, string? evidenceReference, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        AgentId = Guard.NotEmpty(agentId, "agentId");
        Tier = Guard.InRange(tier, 1, 4, "tier");
        AssessorId = Guard.NotBlank(assessorId, "assessorId");
        Summary = Guard.NotBlank(summary, "summary");
        EvidenceReference = Guard.Optional(evidenceReference);
        AssessedAt = now;
        UpdatedAt = now;
    }

    /// <summary>Primary key.</summary>
    public Guid Id { get; private set; }

    /// <summary>Assessed agent.</summary>
    public Guid AgentId { get; private set; }

    /// <summary>Assessed risk tier.</summary>
    public int Tier { get; private set; }

    /// <summary>Identity of the assessor.</summary>
    public string AssessorId { get; private set; } = string.Empty;

    /// <summary>Assessment summary.</summary>
    public string Summary { get; private set; } = string.Empty;

    /// <summary>Pointer to supporting evidence.</summary>
    public string? EvidenceReference { get; private set; }

    /// <summary>Assessment time.</summary>
    public DateTimeOffset AssessedAt { get; private set; }

    /// <summary>Last change time (touched when approvals are added).</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Recorded approvals.</summary>
    public List<RiskApproval> Approvals { get; private set; } = [];

    /// <summary>Five-axis scores (ADR-0012), or <c>null</c> for a legacy declared-tier assessment.</summary>
    public RiskAxisScores? Axes { get; private set; }

    /// <summary>Declared action, output impact and channel, for a five-axis assessment.</summary>
    public RiskDeclaration? Declaration { get; private set; }

    /// <summary>Security reviewer who confirmed the data and action axes.</summary>
    public string? SecurityConfirmedBy { get; private set; }

    /// <summary>When the data and action axes were confirmed.</summary>
    public DateTimeOffset? SecurityConfirmedAt { get; private set; }

    /// <summary>Whether this is a five-axis assessment (otherwise a legacy declared tier).</summary>
    public bool IsFiveAxis => Axes is not null;

    /// <summary>
    /// Proposes a five-axis assessment (GV-G11): the tier is the highest axis, and no axis may be below what the
    /// registry computed from the agent's grants and categories.
    /// </summary>
    /// <param name="agentId">Assessed agent.</param>
    /// <param name="proposerId">Proposer (an enterprise architect or the sponsor).</param>
    /// <param name="computed">Scores the registry computed.</param>
    /// <param name="proposed">Scores proposed; each axis at least the computed one.</param>
    /// <param name="declaration">Declared action, output impact and channel.</param>
    /// <param name="summary">Rationale.</param>
    /// <param name="evidenceReference">Evidence link.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The assessment.</returns>
    /// <exception cref="DomainRuleException">When an axis is out of range or below the computed score.</exception>
    public static RiskAssessment FiveAxis(
        Guid agentId, string proposerId, RiskAxisScores computed, RiskAxisScores proposed, RiskDeclaration declaration, string summary, string? evidenceReference, DateTimeOffset now)
    {
        var axes = proposed.Validated();
        if (!axes.AtLeast(computed))
        {
            throw new DomainRuleException("risk.axis_below_computed", $"Proposed axes {axes} may raise but not lower the computed {computed}.");
        }

        return new RiskAssessment(agentId, axes.Tier, proposerId, summary, evidenceReference, now) { Axes = axes, Declaration = declaration };
    }

    /// <summary>
    /// Confirms the data and action axes (ADR-0012 decision 5); the confirmer must not be the proposer.
    /// </summary>
    /// <param name="reviewerId">Security reviewer.</param>
    /// <param name="now">Current time.</param>
    /// <exception cref="DomainRuleException">When this is a legacy assessment, already confirmed, or self-confirmed.</exception>
    public void ConfirmSecurityAxes(string reviewerId, DateTimeOffset now)
    {
        if (!IsFiveAxis) throw new DomainRuleException("risk.not_five_axis", "Only a five-axis assessment has data and action axes to confirm.");
        if (SecurityConfirmedBy is not null) throw new DomainRuleException("risk.already_confirmed", "The data and action axes are already confirmed.");
        var reviewer = Guard.NotBlank(reviewerId, "reviewerId");
        if (reviewer == AssessorId) throw new DomainRuleException("sod.self_confirmation", "The proposer cannot confirm their own data and action axes.");

        SecurityConfirmedBy = reviewer;
        SecurityConfirmedAt = now;
        UpdatedAt = now;
    }

    /// <summary>
    /// Returns whether this assessment covers what a contract would let the agent reach: five-axis, confirmed, and at
    /// least the computed persona and data axes (GV-G12).
    /// </summary>
    /// <param name="computed">Scores computed for the contract.</param>
    /// <returns><c>true</c> when it covers them.</returns>
    public bool Covers(RiskAxisScores computed) =>
        Axes is { } axes && SecurityConfirmedBy is not null && axes.Persona >= computed.Persona && axes.Data >= computed.Data;

    /// <summary>
    /// Returns whether the assessment carries the approvals and roles the profiles require for its tier.
    /// </summary>
    /// <param name="compliance">Active compliance rules.</param>
    /// <returns><c>true</c> when approved.</returns>
    public bool IsApprovedUnder(ComplianceContext compliance)
    {
        var requirement = compliance.ApprovalRequirementFor(Tier);
        var roles = Approvals.Select(a => a.Role).ToHashSet(StringComparer.Ordinal);
        return Approvals.Count >= requirement.RequiredApprovals && requirement.RequiredRoles.All(roles.Contains);
    }

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Records an approval after enforcing separation of duties.
    /// </summary>
    /// <param name="approverId">Identity of the approver.</param>
    /// <param name="role">Role the approver signs in.</param>
    /// <param name="comment">Optional comment.</param>
    /// <param name="now">Current time.</param>
    /// <exception cref="DomainRuleException">When the approver is the assessor or has already approved.</exception>
    public void Approve(string approverId, string role, string? comment, DateTimeOffset now)
    {
        var approver = Guard.NotBlank(approverId, "approverId");
        if (approver == AssessorId)
        {
            throw new DomainRuleException("sod.self_approval", "The assessor cannot approve their own assessment.");
        }

        if (Approvals.Any(a => a.ApproverId == approver))
        {
            throw new DomainRuleException("sod.duplicate_approver", "Each approver may approve an assessment only once.");
        }

        Approvals.Add(new RiskApproval(approver, Guard.NotBlank(role, "role"), Guard.Optional(comment), now));
        UpdatedAt = now;
    }

    /// <inheritdoc />
    public object ToAuditSnapshot() => new { Id, AgentId, Tier, AssessorId, Summary, EvidenceReference, AssessedAt, Approvals, Axes, Declaration, SecurityConfirmedBy, SecurityConfirmedAt };
}
