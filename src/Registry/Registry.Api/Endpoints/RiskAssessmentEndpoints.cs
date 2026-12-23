using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Registry.Api.Errors;
using Registry.Api.Mapping;
using Registry.Api.Security;
using Registry.Contracts.Agents;
using Registry.Api.Application;
using Registry.Api.Application.Catalog;
using Registry.Domain.Compliance;
using Registry.Domain.Contracts;
using Registry.Domain.Risk;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Endpoints;

/// <summary>
/// Risk-tier assessments and their approvals (<c>/v1/agents/{id}/risk-assessments</c>, RG-F06). The caller is recorded as
/// assessor or approver; separation of duties is enforced by the domain.
/// </summary>
public static class RiskAssessmentEndpoints
{
    /// <summary>
    /// Maps the risk assessment endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapRiskAssessmentEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/agents/{agentId:guid}/risk-assessments").WithTags("Risk");
        group.MapGet("/", ListAsync);
        group.MapPost("/", CreateAsync).RequireAuthorization(RegistryPolicies.Write);
        group.MapPost("/{assessmentId:guid}/approvals", ApproveAsync).RequireAuthorization(RegistryPolicies.Approve);
        group.MapPost("/five-axis", FiveAxisAsync).RequireAuthorization(RegistryPolicies.Write);
        group.MapPost("/{assessmentId:guid}/security-confirmation", ConfirmAsync).RequireAuthorization(RegistryPolicies.SecurityReview);
    }

    /// <summary>
    /// Proposes a five-axis assessment (GV-G11): persona and data axes computed from the agent's latest contract and
    /// declared categories (the proposer may raise them), the other three declared.
    /// </summary>
    private static async Task<IResult> FiveAxisAsync(
        Guid agentId,
        FiveAxisAssessmentRequest request,
        ClaimsPrincipal user,
        RegistryDbContext db,
        CatalogLookup catalog,
        ComplianceContext compliance,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId, cancellationToken) is not { } agent) return ApiProblems.NotFound("agent", agentId);

        var contract = await db.AccessContracts.AsNoTracking()
            .Where(c => c.AgentId == agentId && c.Status != ContractStatus.Rejected && c.Status != ContractStatus.Revoked)
            .OrderByDescending(c => c.Version)
            .FirstOrDefaultAsync(cancellationToken);
        var grants = contract?.Grants ?? [];
        var references = await catalog.ForGrantsAsync(grants, cancellationToken);
        var declaration = new RiskDeclaration(request.Declaration.Action, request.Declaration.OutputImpact, request.Declaration.Channel);
        var computed = RiskAxisCalculator.Compute(grants, references, agent.SensitiveDataCategories, declaration, compliance);
        var proposed = computed with { Persona = request.Persona ?? computed.Persona, Data = request.Data ?? computed.Data };

        var assessment = RiskAssessment.FiveAxis(agentId, user.RequiredActorId(), computed, proposed, declaration, request.Summary, request.EvidenceReference, clock.GetUtcNow());
        db.RiskAssessments.Add(assessment);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/v1/agents/{agentId}/risk-assessments/{assessment.Id}", assessment.ToResponse());
    }

    /// <summary>
    /// Confirms an assessment's data and action axes (security reviewer, not the proposer).
    /// </summary>
    private static async Task<IResult> ConfirmAsync(Guid agentId, Guid assessmentId, ClaimsPrincipal user, RegistryDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (await db.RiskAssessments.FirstOrDefaultAsync(r => r.Id == assessmentId && r.AgentId == agentId, cancellationToken) is not { } assessment)
        {
            return ApiProblems.NotFound("risk assessment", assessmentId);
        }

        assessment.ConfirmSecurityAxes(user.RequiredActorId(), clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(assessment.ToResponse());
    }

    /// <summary>
    /// Lists the agent's assessments, newest first.
    /// </summary>
    private static async Task<IResult> ListAsync(Guid agentId, RegistryDbContext db, CancellationToken cancellationToken)
    {
        var assessments = await db.RiskAssessments.AsNoTracking()
            .Where(r => r.AgentId == agentId)
            .OrderByDescending(r => r.AssessedAt)
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(assessments.Select(r => r.ToResponse()).ToList());
    }

    /// <summary>
    /// Records a new assessment with the caller as assessor.
    /// </summary>
    private static async Task<IResult> CreateAsync(
        Guid agentId,
        RiskAssessmentRequest request,
        ClaimsPrincipal user,
        RegistryDbContext db,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (!await db.Agents.AnyAsync(a => a.Id == agentId, cancellationToken)) return ApiProblems.NotFound("agent", agentId);

        var assessment = new RiskAssessment(agentId, request.Tier, user.RequiredActorId(), request.Summary, request.EvidenceReference, clock.GetUtcNow());
        db.RiskAssessments.Add(assessment);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/v1/agents/{agentId}/risk-assessments/{assessment.Id}", assessment.ToResponse());
    }

    /// <summary>
    /// Records the caller's approval in a role they hold; the approver may be neither the agent's registrant nor its sponsor.
    /// </summary>
    private static async Task<IResult> ApproveAsync(
        Guid agentId,
        Guid assessmentId,
        RiskApprovalRequest request,
        ClaimsPrincipal user,
        RegistryDbContext db,
        ApproverSeparation separation,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (!user.IsInRole(request.Role))
        {
            return ApiProblems.Forbidden($"You do not hold the role '{request.Role}'.");
        }

        var assessment = await db.RiskAssessments.FirstOrDefaultAsync(r => r.Id == assessmentId && r.AgentId == agentId, cancellationToken);
        if (assessment is null) return ApiProblems.NotFound("risk assessment", assessmentId);

        assessment.Approve(user.RequiredActorId(), request.Role, request.Comment, clock.GetUtcNow());
        await separation.EnsureAsync(agentId, user, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(assessment.ToResponse());
    }
}
