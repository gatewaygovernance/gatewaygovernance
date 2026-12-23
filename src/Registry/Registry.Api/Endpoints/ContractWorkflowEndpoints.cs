using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Registry.Api.Application;
using Registry.Api.Application.Catalog;
using Registry.Api.Controls;
using Registry.Api.Errors;
using Registry.Api.Mapping;
using Registry.Api.Security;
using Registry.Contracts.AccessContracts;
using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Domain.Agents;
using Registry.Domain.Contracts;
using Registry.Domain.Risk;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Endpoints;

/// <summary>
/// The contract change workflow (EB-03, RG-F03, registry-audit-trail): submit (pipeline), compliance review (compliance reviewer),
/// approval (approver), revocation (approver). Separation of duties is enforced by the domain and by a database check.
/// </summary>
public static class ContractWorkflowEndpoints
{
    /// <summary>
    /// Maps the workflow endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapContractWorkflowEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/contracts/{id:guid}").WithTags("Contracts");
        group.MapPost("/submit", (Guid id, ClaimsPrincipal user, RegistryDbContext db, TimeProvider clock, CancellationToken ct) =>
                ApplyAsync(id, db, clock, ct, (c, now) => c.Submit(user.RequiredActorId(), now)))
            .RequireAuthorization(RegistryPolicies.ConfigWrite);

        group.MapPost("/review", (Guid id, ReviewRequest request, ClaimsPrincipal user, RegistryDbContext db, TimeProvider clock, CancellationToken ct) =>
                ApplyAsync(id, db, clock, ct, (c, now) => c.Review(user.RequiredActorId(), request.Accept, request.Comment, now)))
            .RequireAuthorization(RegistryPolicies.Review);

        group.MapPost("/approval", ApprovalAsync).RequireAuthorization(RegistryPolicies.Approve);

        group.MapPost("/revoke", (Guid id, RevokeRequest request, ClaimsPrincipal user, RegistryDbContext db, TimeProvider clock, CancellationToken ct) =>
                ApplyAsync(id, db, clock, ct, (c, now) => c.Revoke(user.RequiredActorId(), request.Reason, now)))
            .RequireAuthorization(RegistryPolicies.Approve);
    }

    /// <summary>
    /// Approves or rejects a reviewed version. The approver may not be the agent's registrant or sponsor. Approval
    /// first refuses grants over regulated categories the agent does
    /// not declare, then applies the re-tier rule (GV-G12): a version that adds a persona or regulated data over the
    /// agent's latest approved version (or else its latest revoked one) needs a covering five-axis assessment, and a
    /// first version must stay within the declared scope. It then applies the class-crossing guard (class-limits) for
    /// enterprise agents.
    /// </summary>
    private static async Task<IResult> ApprovalAsync(
        Guid id,
        ApprovalDecisionRequest request,
        ClaimsPrincipal user,
        RegistryDbContext db,
        CatalogLookup catalog,
        ComplianceContext compliance,
        ClassCrossingControl classCrossing,
        ApproverSeparation separation,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (request.Approve && await db.AccessContracts.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken) is { } candidate)
        {
            await separation.EnsureAsync(candidate.AgentId, user, cancellationToken);
            var previous = Retiering.Baseline(await db.AccessContracts.AsNoTracking().Where(c => c.AgentId == candidate.AgentId && c.Id != id).ToListAsync(cancellationToken));
            var assessments = await db.RiskAssessments.AsNoTracking().Where(r => r.AgentId == candidate.AgentId).ToListAsync(cancellationToken);
            var latest = assessments.MaxBy(r => r.AssessedAt);
            var agent = await db.Agents.AsNoTracking().FirstAsync(a => a.Id == candidate.AgentId, cancellationToken);
            DomainRuleException.ThrowIfAny(GrantValidator.UndeclaredCategories(candidate.Grants, agent.SensitiveDataCategories, compliance));
            var references = await catalog.ForGrantsAsync(candidate.Grants.Concat(previous?.Grants ?? []), cancellationToken);
            var tier = EffectiveRiskTier.For(agent.RiskTier, assessments, compliance);
            DomainRuleException.ThrowIfAny(Retiering.Evaluate(previous?.Grants, candidate.Grants, references, agent.SensitiveDataCategories, tier, latest, compliance));
            classCrossing.Apply(agent.ExternalKey, ClassCrossingRules.ForGrants(agent.Class, candidate.Grants, references, compliance));
        }

        return await ApplyAsync(id, db, clock, cancellationToken, (c, now) =>
        {
            if (request.Approve) c.Approve(user.RequiredActorId(), request.Comment, now);
            else c.RejectApproval(user.RequiredActorId(), request.Comment ?? string.Empty, now);
        });
    }

    /// <summary>
    /// Loads a contract, applies one workflow step, saves (raising <c>ContractChanged</c> via the outbox) and returns it.
    /// </summary>
    private static async Task<IResult> ApplyAsync(
        Guid id,
        RegistryDbContext db,
        TimeProvider clock,
        CancellationToken cancellationToken,
        Action<AccessContract, DateTimeOffset> step)
    {
        if (await db.AccessContracts.FindAsync([id], cancellationToken) is not { } contract) return ApiProblems.NotFound("contract", id);

        var now = clock.GetUtcNow();
        step(contract, now);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(contract.ToResponse(now));
    }
}
