using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Registry.Api.Application.Lifecycle;
using Registry.Api.Errors;
using Registry.Api.Mapping;
using Registry.Api.Security;
using Registry.Contracts.Agents;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Persistence;
using DomainLifecycle = Registry.Domain.Lifecycle;

namespace Registry.Api.Endpoints;

/// <summary>
/// Retirement (LC-02) and credential revocations (ADR-0012 decision 8). Starting retirement needs Admin; confirming a
/// revocation the provisioner could not do needs an identity administrator.
/// </summary>
public static class RetirementEndpoints
{
    /// <summary>
    /// Maps the retirement endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapRetirementEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapPost("/agents/{id:guid}/retirement", StartAsync).WithTags("Lifecycle").RequireAuthorization(RegistryPolicies.Administer);
        v1.MapGet("/agents/{id:guid}/retirement", GetAsync).WithTags("Lifecycle");
        v1.MapGet("/credential-revocations", ListAsync).WithTags("Lifecycle");
        v1.MapPost("/credential-revocations/{id:guid}/confirmation", ConfirmAsync).WithTags("Lifecycle").RequireAuthorization(RegistryPolicies.IdentityAdmin);
    }

    /// <summary>
    /// Starts (or resumes) an agent's retirement and returns where it stands.
    /// </summary>
    private static async Task<IResult> StartAsync(
        Guid id, RetirementRequest request, RegistryDbContext db, RetirementProcess retirement, ComplianceContext compliance, CancellationToken cancellationToken)
    {
        if (await db.Agents.FindAsync([id], cancellationToken) is not { } agent) return ApiProblems.NotFound("agent", id);
        await retirement.StartAsync(agent, request.Reason, cancellationToken);
        return TypedResults.Ok(await StatusAsync(agent, db, compliance, cancellationToken));
    }

    /// <summary>
    /// Returns where an agent's retirement stands.
    /// </summary>
    private static async Task<IResult> GetAsync(Guid id, RegistryDbContext db, ComplianceContext compliance, CancellationToken cancellationToken) =>
        await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, cancellationToken) is { } agent
            ? TypedResults.Ok(await StatusAsync(agent, db, compliance, cancellationToken))
            : ApiProblems.NotFound("agent", id);

    /// <summary>
    /// Lists credential revocations, optionally only those with a status (e.g. <c>pending</c>) or for one agent.
    /// </summary>
    private static async Task<IResult> ListAsync(string? status, Guid? agentId, RegistryDbContext db, CancellationToken cancellationToken)
    {
        var query = db.CredentialRevocations.AsNoTracking();
        if (status is not null)
        {
            var parsed = Domain.Common.EnumText.Parse<DomainLifecycle.CredentialRevocationStatus>(status, "status");
            query = query.Where(r => r.Status == parsed);
        }

        if (agentId is { } agent) query = query.Where(r => r.AgentId == agent);
        return TypedResults.Ok((await query.OrderBy(r => r.RequestedAt).ToListAsync(cancellationToken)).Select(ToDto).ToList());
    }

    /// <summary>
    /// Confirms that a pending credential was revoked outside the registry, then resumes the agent's retirement.
    /// </summary>
    private static async Task<IResult> ConfirmAsync(
        Guid id, ClaimsPrincipal user, RegistryDbContext db, RetirementProcess retirement, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (await db.CredentialRevocations.FindAsync([id], cancellationToken) is not { } revocation) return ApiProblems.NotFound("credential revocation", id);
        revocation.Confirm(user.RequiredActorId(), clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        if (await db.Agents.FindAsync([revocation.AgentId], cancellationToken) is { } agent) await retirement.AdvanceAsync(agent, cancellationToken);
        return TypedResults.Ok(ToDto(revocation));
    }

    /// <summary>
    /// Builds the retirement status for an agent.
    /// </summary>
    /// <param name="agent">Agent.</param>
    /// <param name="db">Registry database context.</param>
    /// <param name="compliance">Composed compliance rules.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The status, with the retirement's credential revocations.</returns>
    internal static async Task<RetirementResponse> StatusAsync(Domain.Agents.Agent agent, RegistryDbContext db, ComplianceContext compliance, CancellationToken cancellationToken)
    {
        var revocations = await db.CredentialRevocations.AsNoTracking()
            .Where(r => r.AgentId == agent.Id && r.Reason == CredentialRevoker.Retirement)
            .OrderBy(r => r.RequestedAt)
            .ToListAsync(cancellationToken);
        return new RetirementResponse(agent.ToResponse(compliance), agent.LifecycleState == Domain.Agents.LifecycleState.Retired, revocations.Select(ToDto).ToList());
    }

    /// <summary>
    /// Maps a revocation to its DTO.
    /// </summary>
    private static CredentialRevocationDto ToDto(DomainLifecycle.CredentialRevocation r) => new(
        r.Id, r.AgentId, EnumMapper.Map<EnvironmentType>(r.EnvironmentType), r.PrincipalId, EnumMapper.Map<CredentialKind>(r.CredentialKind), r.Reason, r.Adapter,
        r.Status.ToString().ToLowerInvariant(), r.RequestedAt, r.Detail, r.ConfirmedBy, r.ConfirmedAt);
}
