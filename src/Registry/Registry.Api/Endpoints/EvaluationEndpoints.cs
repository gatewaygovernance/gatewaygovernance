using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Registry.Api.Errors;
using Registry.Api.Security;
using Registry.Contracts.Agents;
using Registry.Domain.Agents;
using Registry.Domain.Common;
using Registry.Infrastructure.Persistence;
using DomainLifecycleState = Registry.Domain.Agents.LifecycleState;

namespace Registry.Api.Endpoints;

/// <summary>
/// Agent evaluations (EV-I04, ADR-0016 decision 2) and the delegation check for orchestrators (AR-F08, decision 4).
/// </summary>
public static class EvaluationEndpoints
{
    /// <summary>
    /// Maps the evaluation endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapEvaluationEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapPost("/agents/{id:guid}/evaluations", RecordAsync).WithTags("Agents").RequireAuthorization(RegistryPolicies.ConfigWrite);
        v1.MapGet("/agents/{id:guid}/evaluations", ListAsync).WithTags("Agents");
    }

    /// <summary>
    /// Maps the delegation check on the gateway group.
    /// </summary>
    /// <param name="gateway">The <c>/v1/gateway</c> group.</param>
    public static void MapDelegationCheck(this RouteGroupBuilder gateway) =>
        gateway.MapGet("/delegations/{callerPrincipal}/{calleeKey}", CheckDelegationAsync);

    /// <summary>
    /// Records an evaluation result.
    /// </summary>
    private static async Task<IResult> RecordAsync(Guid id, EvaluationRequest request, ClaimsPrincipal user, RegistryDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (!await db.Agents.AnyAsync(a => a.Id == id, cancellationToken)) return ApiProblems.NotFound("agent", id);
        var evaluation = AgentEvaluation.Record(
            id, request.Suite, request.Score, request.Dataset, request.DatasetOwner, request.EvaluatedAt, request.Evidence, user.RequiredActorId(), clock.GetUtcNow());
        db.AgentEvaluations.Add(evaluation);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/v1/agents/{id}/evaluations/{evaluation.Id}", ToResponse(evaluation));
    }

    /// <summary>
    /// Lists an agent's evaluations, newest first.
    /// </summary>
    private static async Task<IResult> ListAsync(Guid id, RegistryDbContext db, CancellationToken cancellationToken) =>
        TypedResults.Ok((await db.AgentEvaluations.AsNoTracking().Where(e => e.AgentId == id).OrderByDescending(e => e.EvaluatedAt).ToListAsync(cancellationToken))
            .Select(ToResponse)
            .ToList());

    /// <summary>
    /// Allows a call only between two distinct, active agents whose identities are active; anything unknown is refused.
    /// </summary>
    private static async Task<IResult> CheckDelegationAsync(string callerPrincipal, string calleeKey, RegistryDbContext db, CancellationToken cancellationToken)
    {
        var caller = await db.Agents.AsNoTracking().SingleByPrincipalAsync(callerPrincipal, cancellationToken);
        var callee = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.ExternalKey == calleeKey, cancellationToken);
        var reason = (caller, callee) switch
        {
            (null, _) => "caller_unknown",
            (_, null) => "callee_unknown",
            _ when caller.Id == callee.Id => "self_delegation",
            _ when caller.LifecycleState != DomainLifecycleState.Active || caller.Environments.First(e => e.IdentityPrincipalId == callerPrincipal).State != Registry.Domain.Agents.IdentityState.Active => "caller_not_active",
            _ when callee.LifecycleState != DomainLifecycleState.Active || callee.Environments.All(e => e.State != Registry.Domain.Agents.IdentityState.Active) => "callee_not_active",
            _ => null,
        };
        return TypedResults.Ok(new DelegationDecision(reason is null, reason));
    }

    /// <summary>
    /// Returns each agent's latest evaluation.
    /// </summary>
    /// <param name="db">Registry database context.</param>
    /// <param name="agentIds">Agents.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Latest evaluation per agent id; agents without one are absent.</returns>
    public static async Task<IReadOnlyDictionary<Guid, AgentEvaluation>> LatestAsync(RegistryDbContext db, IReadOnlyCollection<Guid> agentIds, CancellationToken cancellationToken)
    {
        var ids = agentIds.ToList();
        return (await db.AgentEvaluations.AsNoTracking().Where(e => ids.Contains(e.AgentId)).ToListAsync(cancellationToken))
            .GroupBy(e => e.AgentId)
            .ToDictionary(g => g.Key, g => g.MaxBy(e => e.EvaluatedAt)!);
    }

    /// <summary>
    /// Maps an evaluation to its response.
    /// </summary>
    private static EvaluationResponse ToResponse(AgentEvaluation e) =>
        new(e.Id, e.AgentId, e.Suite, e.Score, e.Dataset, e.DatasetOwner, e.EvaluatedAt, e.Evidence, e.RecordedBy);
}
