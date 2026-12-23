using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Registry.Api.Application;
using Registry.Api.Application.Lifecycle;
using Registry.Api.Errors;
using Registry.Api.Mapping;
using Registry.Api.Security;
using Registry.Contracts.Agents;
using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Persistence;
using DomainAgents = Registry.Domain.Agents;
using DomainLifecycle = Registry.Domain.Lifecycle;

namespace Registry.Api.Endpoints;

/// <summary>
/// Lifecycle after activation (ADR-0012 decisions 7 and 8): sponsor departure and reassignment, the recertification
/// campaign and decisions, and the on-demand lifecycle sweep and departure poll.
/// </summary>
public static class LifecycleEndpoints
{
    /// <summary>Longest look-ahead for the recertification campaign.</summary>
    private const int MaxCampaignDays = 365;

    /// <summary>
    /// Maps the lifecycle endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapLifecycleEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapPost("/persons/{id:guid}/deactivation", DeactivateAsync).WithTags("People").RequireAuthorization(RegistryPolicies.PeopleSync);
        v1.MapPut("/agents/{id:guid}/sponsor", ReassignSponsorAsync).WithTags("Agents").RequireAuthorization(RegistryPolicies.SponsorAssign);
        v1.MapPost("/agents/{id:guid}/recertifications", RecertifyAsync).WithTags("Lifecycle").RequireAuthorization(RegistryPolicies.Approve);
        v1.MapGet("/agents/{id:guid}/recertifications", HistoryAsync).WithTags("Lifecycle");
        v1.MapGet("/recertifications/due", DueAsync).WithTags("Lifecycle");
        v1.MapPost("/lifecycle/sweeps", (LifecycleSweep sweep, CancellationToken ct) => sweep.RunAsync(ct)).WithTags("Lifecycle").RequireAuthorization(RegistryPolicies.Administer);
        v1.MapPost("/lifecycle/departure-polls", (DeparturePoll poll, CancellationToken ct) => poll.RunAsync(ct)).WithTags("Lifecycle").RequireAuthorization(RegistryPolicies.PeopleSync);
        v1.MapPost("/agents/{id:guid}/promotion", PromoteAsync).WithTags("Lifecycle").RequireAuthorization(RegistryPolicies.Administer);
    }

    /// <summary>
    /// Records that a person left (SP-03): they can no longer hold roles, per-environment sponsorships they held are
    /// removed, and each agent they sponsor starts the profile's reassignment timer.
    /// </summary>
    private static async Task<IResult> DeactivateAsync(
        Guid id, PersonDeactivationRequest request, RegistryDbContext db, SponsorDeparture departure, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (await db.Persons.FindAsync([id], cancellationToken) is not { } person) return ApiProblems.NotFound("person", id);
        Guard.NotBlank(request.Reason, "reason");

        var vacancies = await departure.DepartAsync(person, cancellationToken);
        return TypedResults.Ok(new PersonDeactivationResponse(id, person.DeactivatedAt ?? clock.GetUtcNow(), vacancies));
    }

    /// <summary>
    /// Promotes an enterprise agent across class (class-limits): its application-class successor must already be registered,
    /// re-assessed and active (GV-G12). Both agents record the promotion, and the enterprise agent is retired, so its
    /// identities and credentials stop working.
    /// </summary>
    private static async Task<IResult> PromoteAsync(
        Guid id, PromotionRequest request, RegistryDbContext db, RetirementProcess retirement, ComplianceContext compliance, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (await db.Agents.FindAsync([id], cancellationToken) is not { } agent) return ApiProblems.NotFound("agent", id);
        if (await db.Agents.FindAsync([request.SuccessorId], cancellationToken) is not { } successor) return ApiProblems.NotFound("agent", request.SuccessorId);
        Guard.NotBlank(request.Reason, "reason");

        agent.PromoteTo(successor, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        await retirement.StartAsync(agent, $"promoted to {successor.ExternalKey}: {request.Reason}", cancellationToken);
        return TypedResults.Ok(await RetirementEndpoints.StatusAsync(agent, db, compliance, cancellationToken));
    }

    /// <summary>
    /// Reassigns an agent's sponsor to an active person other than the caller.
    /// </summary>

    private static async Task<IResult> ReassignSponsorAsync(
        Guid id, SponsorReassignmentRequest request, ClaimsPrincipal user, RegistryDbContext db, CallerResolver caller, ComplianceContext compliance, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (await db.Agents.FindAsync([id], cancellationToken) is not { } agent) return ApiProblems.NotFound("agent", id);
        if (await db.Persons.FindAsync([request.SponsorId], cancellationToken) is not { Active: true })
        {
            throw new DomainRuleException("sponsor.not_active", $"Person '{request.SponsorId}' is not an active person.");
        }

        var assigner = await caller.PersonIdAsync(user, cancellationToken)
                       ?? throw new DomainRuleException("sod.approver_unidentified", "The caller has no person record, so self-sponsorship cannot be ruled out.");
        if (assigner == request.SponsorId)
        {
            throw new DomainRuleException("sod.self_sponsorship", "A sponsor assigner cannot assign themselves as sponsor.");
        }

        agent.ReassignSponsor(request.SponsorId, request.Reason, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(agent.ToResponse(compliance));
    }

    /// <summary>
    /// Records a recertification (SP-05). Renew and reduce restart the clock; retire starts retirement. The reviewer
    /// may be neither the agent's registrant nor its sponsor.
    /// </summary>
    private static async Task<IResult> RecertifyAsync(
        Guid id, RecertificationRequest request, ClaimsPrincipal user, RegistryDbContext db, ApproverSeparation separation, AgentGrantsQuery grants,
        RetirementProcess retirement, ComplianceContext compliance, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (await db.Agents.FindAsync([id], cancellationToken) is not { } agent) return ApiProblems.NotFound("agent", id);
        var actor = user.RequiredActorId();
        await separation.EnsureAsync(id, user, cancellationToken);

        var now = clock.GetUtcNow();
        var decision = EnumMapper.Map<DomainLifecycle.RecertificationDecision>(request.Decision);
        var previous = await db.Recertifications.AsNoTracking().Where(r => r.AgentId == id).OrderByDescending(r => r.DecidedAt).FirstOrDefaultAsync(cancellationToken);
        var inForce = (await grants.InForceAsync([id], cancellationToken))[id];
        var record = DomainLifecycle.Recertification.Record(id, decision, actor, request.Notes, [.. inForce], previous, now);
        db.Recertifications.Add(record);
        if (decision == DomainLifecycle.RecertificationDecision.Retire)
        {
            await db.SaveChangesAsync(cancellationToken);
            await retirement.StartAsync(agent, $"recertification: {record.Notes}", cancellationToken);
        }
        else
        {
            agent.Recertify(compliance.Lifecycle, $"{request.Decision.ToString().ToLowerInvariant()} by {actor}", now);
            await db.SaveChangesAsync(cancellationToken);
        }

        return TypedResults.Ok(ToResponse(record));
    }

    /// <summary>
    /// Lists an agent's recertifications, newest first.
    /// </summary>
    private static async Task<IResult> HistoryAsync(Guid id, RegistryDbContext db, CancellationToken cancellationToken) =>
        TypedResults.Ok((await db.Recertifications.AsNoTracking().Where(r => r.AgentId == id).OrderByDescending(r => r.DecidedAt).ToListAsync(cancellationToken))
            .Select(ToResponse)
            .ToList());

    /// <summary>
    /// The recertification campaign: agents whose recertification or expiry falls within the window (default 30
    /// days, overdue included), with the grants added since their last recertification listed for review.
    /// </summary>
    private static async Task<IResult> DueAsync(int? withinDays, RegistryDbContext db, AgentGrantsQuery grants, TimeProvider clock, CancellationToken cancellationToken)
    {
        var horizon = clock.GetUtcNow().AddDays(Guard.InRange(withinDays ?? 30, 0, MaxCampaignDays, "withinDays"));
        var agents = await db.Agents.AsNoTracking()
            .Where(a => a.LifecycleState != DomainAgents.LifecycleState.Retired && a.LifecycleState != DomainAgents.LifecycleState.Retiring)
            .Where(a => a.RecertificationDueAt <= horizon || a.ExpiresAt <= horizon)
            .OrderBy(a => a.RecertificationDueAt)
            .ToListAsync(cancellationToken);
        var ids = agents.Select(a => a.Id).ToList();
        var inForce = await grants.InForceAsync(ids, cancellationToken);
        var last = (await db.Recertifications.AsNoTracking().Where(r => ids.Contains(r.AgentId)).ToListAsync(cancellationToken))
            .GroupBy(r => r.AgentId)
            .ToDictionary(g => g.Key, g => g.MaxBy(r => r.DecidedAt)!);

        var evaluations = await EvaluationEndpoints.LatestAsync(db, ids, cancellationToken);
        return TypedResults.Ok(agents.Select(a => new RecertificationDueDto(
                a.Id, a.ExternalKey, a.Name, a.SponsorId, EnumMapper.Map<LifecycleState>(a.LifecycleState), a.RecertificationDueAt, a.ExpiresAt, a.LastRecertifiedAt,
                inForce[a.Id], inForce[a.Id].Except(last.TryGetValue(a.Id, out var previous) ? previous.GrantsReviewed : [], StringComparer.Ordinal).ToList(),
                evaluations.GetValueOrDefault(a.Id)?.Score, evaluations.GetValueOrDefault(a.Id)?.EvaluatedAt))
            .ToList());
    }

    /// <summary>
    /// Maps a recertification to its response.
    /// </summary>
    private static RecertificationResponse ToResponse(DomainLifecycle.Recertification record) => new(
        record.Id, record.AgentId, EnumMapper.Map<RecertificationDecision>(record.Decision), record.DecidedBy, record.DecidedAt, record.Notes,
        record.GrantsReviewed, record.GrantsAdded);
}
