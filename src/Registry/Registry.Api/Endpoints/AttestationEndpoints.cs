using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Registry.Api.Errors;
using Registry.Api.Mapping;
using Registry.Api.Security;
using Registry.Contracts.Agents;
using Registry.Domain.Attestations;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Endpoints;

/// <summary>
/// Identity attestations for agents (<c>/v1/agents/{id}/attestations</c>, identity-attestation). The caller is recorded as attester.
/// </summary>
public static class AttestationEndpoints
{
    /// <summary>
    /// Maps the attestation endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapAttestationEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/agents/{agentId:guid}/attestations").WithTags("Attestations");
        group.MapGet("/", ListAsync);
        group.MapPost("/", CreateAsync).RequireAuthorization(RegistryPolicies.Approve);
    }

    /// <summary>
    /// Lists the agent's attestations, newest first.
    /// </summary>
    private static async Task<IResult> ListAsync(Guid agentId, RegistryDbContext db, CancellationToken cancellationToken)
    {
        var attestations = await db.Attestations.AsNoTracking()
            .Where(a => a.AgentId == agentId)
            .OrderByDescending(a => a.AttestedAt)
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(attestations.Select(a => a.ToResponse()).ToList());
    }

    /// <summary>
    /// Records an attestation of one of the agent's environment principals.
    /// </summary>
    private static async Task<IResult> CreateAsync(
        Guid agentId,
        AttestationRequest request,
        ClaimsPrincipal user,
        RegistryDbContext db,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (await db.Agents.FindAsync([agentId], cancellationToken) is not { } agent) return ApiProblems.NotFound("agent", agentId);

        var attestation = Attestation.ForAgent(
            agent, request.Method, request.Subject, user.RequiredActorId(), request.EvidenceReference, request.ExpiresAt, clock.GetUtcNow());
        db.Attestations.Add(attestation);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/v1/agents/{agentId}/attestations/{attestation.Id}", attestation.ToResponse());
    }
}
