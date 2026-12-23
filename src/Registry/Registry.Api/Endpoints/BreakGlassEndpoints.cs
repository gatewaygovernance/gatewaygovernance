using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Registry.Api.Application;
using Registry.Api.Application.Catalog;
using Registry.Api.Errors;
using Registry.Api.Mapping;
using Registry.Api.Security;
using Registry.Contracts.BreakGlass;
using Registry.Domain.BreakGlass;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Endpoints;

/// <summary>
/// Emergency access (<c>/v1/agents/{id}/break-glass</c>, <c>/v1/break-glass/{id}</c>): request by an editor (the
/// emergency path must not depend on the pipeline), independent approvals, revocation, post-incident review, and the
/// mirrored gateway enforcement history.
/// </summary>
public static class BreakGlassEndpoints
{
    /// <summary>
    /// Maps the break-glass and enforcement-record endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapBreakGlassEndpoints(this RouteGroupBuilder v1)
    {
        var byAgent = v1.MapGroup("/agents/{agentId:guid}/break-glass").WithTags("Break-glass");
        byAgent.MapGet("/", ListAsync);
        byAgent.MapPost("/", RequestAsync).RequireAuthorization(RegistryPolicies.Write);

        var byId = v1.MapGroup("/break-glass/{id:guid}").WithTags("Break-glass");
        byId.MapPost("/approval", ApproveAsync).RequireAuthorization(RegistryPolicies.Approve);
        byId.MapPost("/revoke", (Guid id, Contracts.AccessContracts.RevokeRequest request, ClaimsPrincipal user, RegistryDbContext db, TimeProvider clock, CancellationToken ct) =>
            ApplyAsync(id, db, clock, ct, (g, now) => g.Revoke(user.RequiredActorId(), request.Reason, now))).RequireAuthorization(RegistryPolicies.Approve);
        byId.MapPost("/review", (Guid id, BreakGlassReviewRequest request, ClaimsPrincipal user, RegistryDbContext db, TimeProvider clock, CancellationToken ct) =>
            ApplyAsync(id, db, clock, ct, (g, now) => g.RecordReview(user.RequiredActorId(), request.Summary, now))).RequireAuthorization(RegistryPolicies.Review);

        v1.MapGet("/reports/break-glass-pending-review", PendingReviewAsync).WithTags("Reports");
        v1.MapGet("/enforcement-records", EnforcementRecordsAsync).WithTags("Enforcement");
    }

    /// <summary>
    /// Lists an agent's break-glass grants, newest first.
    /// </summary>
    private static async Task<IResult> ListAsync(Guid agentId, RegistryDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        var grants = await db.BreakGlassGrants.AsNoTracking().Where(g => g.AgentId == agentId).OrderByDescending(g => g.RequestedAt).ToListAsync(cancellationToken);
        var now = clock.GetUtcNow();
        return TypedResults.Ok(grants.Select(g => g.ToResponse(now)).ToList());
    }

    /// <summary>
    /// Requests emergency access for an agent.
    /// </summary>
    private static async Task<IResult> RequestAsync(
        Guid agentId,
        BreakGlassRequest request,
        ClaimsPrincipal user,
        RegistryDbContext db,
        CatalogLookup catalog,
        ComplianceContext compliance,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (!await db.Agents.AnyAsync(a => a.Id == agentId, cancellationToken)) return ApiProblems.NotFound("agent", agentId);

        var grants = request.Grants.Select(g => g.ToGrant()).ToList();
        var references = await catalog.ForGrantsAsync(grants, cancellationToken);
        var grant = BreakGlassGrant.Request(agentId, grants, request.Reason, request.DurationMinutes, compliance, references, user.RequiredActorId(), clock.GetUtcNow());
        db.BreakGlassGrants.Add(grant);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/v1/break-glass/{grant.Id}", grant.ToResponse(clock.GetUtcNow()));
    }

    /// <summary>
    /// Records an approval; the approver may be neither the requester nor the agent's registrant or sponsor.
    /// </summary>
    private static async Task<IResult> ApproveAsync(
        Guid id, ClaimsPrincipal user, RegistryDbContext db, ApproverSeparation separation, ComplianceContext compliance, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (await db.BreakGlassGrants.AsNoTracking().Where(g => g.Id == id).Select(g => (Guid?)g.AgentId).FirstOrDefaultAsync(cancellationToken) is { } agentId)
        {
            await separation.EnsureAsync(agentId, user, cancellationToken);
        }

        return await ApplyAsync(id, db, clock, cancellationToken, (g, now) => g.Approve(user.RequiredActorId(), compliance, now));
    }

    /// <summary>
    /// Lists ended grants without a post-incident review.
    /// </summary>
    private static async Task<IResult> PendingReviewAsync(RegistryDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var candidates = await db.BreakGlassGrants.AsNoTracking().Where(g => g.ActivatedAt != null && g.ReviewedAt == null).ToListAsync(cancellationToken);
        return TypedResults.Ok(candidates.Where(g => g.RequiresReview(now)).Select(g => g.ToResponse(now)).ToList());
    }

    /// <summary>
    /// Lists mirrored gateway enforcement actions, newest first.
    /// </summary>
    private static async Task<IResult> EnforcementRecordsAsync(RegistryDbContext db, Guid? agentId, CancellationToken cancellationToken)
    {
        var query = db.EnforcementRecords.AsNoTracking();
        if (agentId is { } id) query = query.Where(r => r.AgentId == id);
        var records = await query.OrderByDescending(r => r.SetAt).Take(500).ToListAsync(cancellationToken);
        return TypedResults.Ok(records.Select(r => r.ToDto()).ToList());
    }

    /// <summary>
    /// Loads a grant, applies one step, saves (raising <c>BreakGlassChanged</c>) and returns it.
    /// </summary>
    private static async Task<IResult> ApplyAsync(Guid id, RegistryDbContext db, TimeProvider clock, CancellationToken cancellationToken, Action<BreakGlassGrant, DateTimeOffset> step)
    {
        if (await db.BreakGlassGrants.FindAsync([id], cancellationToken) is not { } grant) return ApiProblems.NotFound("break-glass grant", id);

        var now = clock.GetUtcNow();
        step(grant, now);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(grant.ToResponse(now));
    }
}
