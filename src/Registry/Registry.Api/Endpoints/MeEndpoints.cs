using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Registry.Api.Application.Lifecycle;
using Registry.Api.Mapping;
using Registry.Api.Security;
using Registry.Contracts.Agents;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Persistence;
using DomainAgents = Registry.Domain.Agents;

namespace Registry.Api.Endpoints;

/// <summary>
/// The caller's own view (<c>/v1/me</c>): the agents they sponsor (ID-F04, SP-04, ADR-0012 decision 10).
/// </summary>
public static class MeEndpoints
{
    /// <summary>
    /// Maps the endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapMeEndpoints(this RouteGroupBuilder v1) =>
        v1.MapGet("/me/agents", SponsoredAsync).WithTags("People");

    /// <summary>
    /// Lists the agents the caller sponsors, as the agent's sponsor or for one environment, with their reach and dates.
    /// A caller with no person record sees an empty list.
    /// </summary>
    private static async Task<IResult> SponsoredAsync(
        ClaimsPrincipal user, CallerResolver caller, RegistryDbContext db, AgentGrantsQuery grants, ComplianceContext compliance, CancellationToken cancellationToken)
    {
        if (await caller.PersonIdAsync(user, cancellationToken) is not { } person) return TypedResults.Ok(Array.Empty<SponsoredAgentDto>());

        var agents = await db.Agents.AsNoTracking()
            .Where(a => a.LifecycleState != DomainAgents.LifecycleState.Retired)
            .Where(a => a.SponsorId == person || a.Environments.Any(e => e.SponsorOverrideId == person))
            .OrderBy(a => a.ExternalKey)
            .ToListAsync(cancellationToken);
        var inForce = await grants.InForceAsync(agents.Select(a => a.Id).ToList(), cancellationToken);
        var evaluations = await EvaluationEndpoints.LatestAsync(db, agents.Select(a => a.Id).ToList(), cancellationToken);

        return TypedResults.Ok(agents.Select(a => new SponsoredAgentDto(
                a.Id, a.ExternalKey, a.Name, a.Purpose, a.Audience, EnumMapper.Map<LifecycleState>(a.LifecycleState), a.RiskTier,
                a.SensitiveDataCategories.Where(compliance.IsRegulated).ToList(), inForce[a.Id], a.RecertificationDueAt, a.ExpiresAt,
                a.Environments.Where(e => a.SponsorId == person || e.SponsorOverrideId == person).Select(e => EnumMapper.Map<EnvironmentType>(e.EnvironmentType)).ToList(),
                evaluations.GetValueOrDefault(a.Id)?.Score, evaluations.GetValueOrDefault(a.Id)?.EvaluatedAt))
            .ToList());
    }
}
