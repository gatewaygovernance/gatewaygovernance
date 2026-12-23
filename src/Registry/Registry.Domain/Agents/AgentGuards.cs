using Registry.Domain.Common;

namespace Registry.Domain.Agents;

/// <summary>
/// Profile-driven lifecycle guards. The same checks back state transitions and the registration-completeness report,
/// so "what blocks this agent" has exactly one definition.
/// </summary>
public static class AgentGuards
{
    /// <summary>
    /// Checks required before an agent moves from Draft to Approved: a risk assessment at the agent's tier with the
    /// approvals the active profiles demand, and every vendor holding the agreements its data categories require.
    /// </summary>
    /// <param name="agent">Agent under evaluation.</param>
    /// <param name="context">Loaded guard inputs.</param>
    /// <returns>All violations; empty when approval may proceed.</returns>
    public static IReadOnlyList<GuardViolation> ForApproval(Agent agent, GuardContext context)
    {
        var violations = new List<GuardViolation>();
        violations.AddRange(CheckRiskAssessment(agent, context));
        violations.AddRange(CheckVendorAgreements(agent, context));
        return violations;
    }

    /// <summary>
    /// Checks required before an agent becomes Active (from Approved or Suspended): vendor agreements still in force,
    /// at least one environment, and a current attestation of one of its identity principals.
    /// </summary>
    /// <param name="agent">Agent under evaluation.</param>
    /// <param name="context">Loaded guard inputs.</param>
    /// <returns>All violations; empty when activation may proceed.</returns>
    public static IReadOnlyList<GuardViolation> ForActivation(Agent agent, GuardContext context)
    {
        var violations = new List<GuardViolation>();
        violations.AddRange(CheckVendorAgreements(agent, context));
        violations.AddRange(CheckEnvironmentsAndAttestation(agent, context));
        return violations;
    }

    /// <summary>
    /// Separation of duties for approval and activation (SP-06, ADR-0012 decision 9): the principal that registered
    /// the agent, and the agent's sponsor, may not approve or activate it.
    /// </summary>
    /// <param name="agent">Agent under evaluation.</param>
    /// <param name="context">Loaded guard inputs, including the actor.</param>
    /// <returns>All violations.</returns>
    public static IReadOnlyList<GuardViolation> ForSeparationOfDuties(Agent agent, GuardContext context) =>
        ForApprover(agent, context.ActorId, context.ActorPersonId);

    /// <summary>
    /// Separation of duties for anything approved about an agent: its lifecycle, contracts, break-glass grants, risk
    /// assessments and recertifications (SP-06). The approver may be neither the registrant, nor the agent's sponsor,
    /// nor a per-environment sponsor. It fails closed: a caller with no person record cannot be told apart from the
    /// sponsor, so is refused.
    /// </summary>
    /// <param name="agent">Agent concerned.</param>
    /// <param name="actorId">Approving principal, or <c>null</c> for the system.</param>
    /// <param name="actorPersonId">That principal's person record, if exactly one carries its subject.</param>
    /// <returns>All violations.</returns>
    public static IReadOnlyList<GuardViolation> ForApprover(Agent agent, string? actorId, Guid? actorPersonId)
    {
        var violations = new List<GuardViolation>();
        if (actorId is not null && actorId == agent.CreatedBy)
        {
            violations.Add(new GuardViolation("sod.creator_approval", "The principal that registered the agent cannot approve it or its access."));
        }

        if (actorId is not null && actorPersonId is null)
        {
            violations.Add(new GuardViolation("sod.approver_unidentified", "The caller has no person record, so separation from the agent's sponsor cannot be shown."));
        }

        if (actorPersonId is { } person && (person == agent.SponsorId || agent.Environments.Any(e => e.SponsorOverrideId == person)))
        {
            violations.Add(new GuardViolation("sod.sponsor_approval", "The agent's sponsor cannot approve it or its access."));
        }

        return violations;
    }

    /// <summary>
    /// Lifecycle checks before (re)activation (LC-03, SP-03, SP-05): not expired, recertification not overdue, and a
    /// sponsor in place.
    /// </summary>
    /// <param name="agent">Agent under evaluation.</param>
    /// <param name="context">Loaded guard inputs.</param>
    /// <returns>All violations.</returns>
    public static IReadOnlyList<GuardViolation> ForLifecycle(Agent agent, GuardContext context)
    {
        var violations = new List<GuardViolation>();
        if (agent.ExpiresAt is { } expires && expires <= context.Now)
        {
            violations.Add(new GuardViolation("lifecycle.expired", $"The agent expired at {expires:O}; recertify it to renew."));
        }

        if (agent.RecertificationDueAt is { } due && due <= context.Now)
        {
            violations.Add(new GuardViolation("lifecycle.recertification_overdue", $"Recertification was due at {due:O}."));
        }

        if (agent.SponsorVacantSince is not null)
        {
            violations.Add(new GuardViolation("sponsor.vacant", "The agent's sponsor has left; a sponsor assigner must reassign it."));
        }

        return violations;
    }

    /// <summary>
    /// Verifies the latest risk assessment matches the agent's tier and carries the required approvals and roles.
    /// </summary>
    private static IEnumerable<GuardViolation> CheckRiskAssessment(Agent agent, GuardContext context)
    {
        var assessment = context.LatestAssessment;
        if (assessment is null)
        {
            yield return new GuardViolation("risk.assessment_missing", "A risk assessment is required before approval.");
            yield break;
        }

        if (assessment.Tier != agent.RiskTier)
        {
            yield return new GuardViolation(
                "risk.tier_mismatch",
                $"The latest risk assessment is for tier {assessment.Tier} but the agent is tier {agent.RiskTier}.");
            yield break;
        }

        if (assessment.IsFiveAxis && assessment.SecurityConfirmedBy is null)
        {
            yield return new GuardViolation("risk.security_confirmation_missing", "A security reviewer must confirm the assessment's data and action axes.");
        }

        var requirement = context.Compliance.ApprovalRequirementFor(agent.RiskTier);
        if (assessment.Approvals.Count < requirement.RequiredApprovals)
        {
            yield return new GuardViolation(
                "risk.approvals_insufficient",
                $"Tier {agent.RiskTier} requires {requirement.RequiredApprovals} approval(s); {assessment.Approvals.Count} recorded.");
        }

        var presentRoles = assessment.Approvals.Select(a => a.Role).ToHashSet(StringComparer.Ordinal);
        foreach (var role in requirement.RequiredRoles.Where(r => !presentRoles.Contains(r)).Order(StringComparer.Ordinal))
        {
            yield return new GuardViolation("risk.approver_role_missing", $"An approval by role '{role}' is required for tier {agent.RiskTier}.");
        }
    }

    /// <summary>
    /// Verifies every vendor referenced by the agent holds each agreement type its sensitive categories require.
    /// </summary>
    private static IEnumerable<GuardViolation> CheckVendorAgreements(Agent agent, GuardContext context)
    {
        var requiredTypes = context.Compliance.RequiredAgreementsFor(agent.SensitiveDataCategories);
        foreach (var vendorId in agent.VendorIds)
        {
            if (!context.Vendors.TryGetValue(vendorId, out var vendor))
            {
                yield return new GuardViolation("vendor.not_found", $"Vendor '{vendorId}' referenced by the agent does not exist.");
                continue;
            }

            foreach (var type in requiredTypes.Where(t => !vendor.HasAgreementInForce(t, context.Today)))
            {
                yield return new GuardViolation(
                    "vendor.agreement_missing",
                    $"Vendor '{vendor.Name}' has no in-force '{type}' agreement, required for the agent's data categories.");
            }
        }
    }

    /// <summary>
    /// Verifies the agent has an environment and a valid attestation for one of its environment principals.
    /// </summary>
    private static IEnumerable<GuardViolation> CheckEnvironmentsAndAttestation(Agent agent, GuardContext context)
    {
        if (agent.Environments.Count == 0)
        {
            yield return new GuardViolation("environment.missing", "At least one environment with an identity principal is required.");
        }

        var principals = agent.Environments.Select(e => e.IdentityPrincipalId).ToHashSet(StringComparer.Ordinal);
        var attested = context.Attestations.Any(a => a.IsValidAt(context.Now) && principals.Contains(a.Subject));
        if (!attested)
        {
            yield return new GuardViolation(
                "attestation.missing_or_expired",
                "A current attestation of one of the agent's identity principals is required.");
        }
    }
}
