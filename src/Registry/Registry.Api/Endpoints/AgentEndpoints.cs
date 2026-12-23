using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Registry.Api.Application;
using Registry.Api.Controls;
using Registry.Api.Errors;
using Registry.Api.Mapping;
using Registry.Api.Security;
using Registry.Contracts.Agents;
using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Persistence;
using DomainAgents = Registry.Domain.Agents;

namespace Registry.Api.Endpoints;

/// <summary>
/// Registration endpoints for agents (<c>/v1/agents</c>, RG-F01). Lifecycle changes, risk assessments and attestations
/// live in their own endpoint classes.
/// </summary>
public static class AgentEndpoints
{
    /// <summary>
    /// Maps the agent registration endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapAgentEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/agents").WithTags("Agents");
        group.MapGet("/", ListAsync);
        group.MapGet("/{id:guid}", GetAsync);
        group.MapPost("/", RegisterAsync).RequireAuthorization(RegistryPolicies.Write);
        group.MapPut("/{id:guid}", UpdateAsync).RequireAuthorization(RegistryPolicies.Write);
        group.MapPut("/{id:guid}/identities", ReplaceIdentitiesAsync).RequireAuthorization(RegistryPolicies.IdentityAdmin);
        group.MapPost("/{id:guid}/identities/{environment}/state", SetIdentityStateAsync).RequireAuthorization(RegistryPolicies.IdentityAdmin);
    }

    /// <summary>
    /// Adds, changes, relabels or removes identities (identity administrators): outside Draft the only way, because a
    /// listed principal receives the agent's effective policy. Identities added to a live agent start suspended.
    /// </summary>
    private static async Task<IResult> ReplaceIdentitiesAsync(
        Guid id, IdentitiesRequest request, RegistryDbContext db, AgentReferenceValidator references, ComplianceContext compliance, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (await db.Agents.FindAsync([id], cancellationToken) is not { } agent) return ApiProblems.NotFound("agent", id);

        var environments = (request.Environments ?? []).Select(e => e.ToEnvironment()).ToList();
        await references.ValidatePrincipalsAsync(environments, agent.Id, cancellationToken);
        agent.ReplaceIdentities(environments, request.Reason, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(agent.ToResponse(compliance));
    }

    /// <summary>
    /// Suspends, resumes or disables one environment's identity (ADR-0012 decision 2).
    /// </summary>
    private static async Task<IResult> SetIdentityStateAsync(
        Guid id, string environment, IdentityStateRequest request, RegistryDbContext db, ComplianceContext compliance, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (await db.Agents.FindAsync([id], cancellationToken) is not { } agent) return ApiProblems.NotFound("agent", id);

        agent.SetIdentityState(
            EnumText.Parse<DomainAgents.EnvironmentType>(environment, "environment"), EnumMapper.Map<DomainAgents.IdentityState>(request.State), request.Reason, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(agent.ToResponse(compliance));
    }

    /// <summary>
    /// Lists agents, optionally filtered by state, sponsor, theme, sensitive data category or external key.
    /// </summary>
    private static async Task<IResult> ListAsync(
        RegistryDbContext db,
        ComplianceContext compliance,
        LifecycleState? state,
        Guid? sponsorId,
        Guid? themeId,
        string? category,
        string? externalKey,
        CancellationToken cancellationToken)
    {
        var query = db.Agents.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(externalKey)) query = query.Where(a => a.ExternalKey == externalKey);
        if (state is { } s)
        {
            var domainState = EnumMapper.Map<DomainAgents.LifecycleState>(s);
            query = query.Where(a => a.LifecycleState == domainState);
        }

        if (sponsorId is { } sponsor) query = query.Where(a => a.SponsorId == sponsor);
        if (themeId is { } theme) query = query.Where(a => a.BusinessThemeId == theme);
        if (!string.IsNullOrWhiteSpace(category)) query = query.Where(a => a.SensitiveDataCategories.Contains(category));

        var agents = await query.OrderBy(a => a.ExternalKey).ToListAsync(cancellationToken);
        return TypedResults.Ok(agents.Select(a => a.ToResponse(compliance)).ToList());
    }

    /// <summary>
    /// Returns one agent.
    /// </summary>
    private static async Task<IResult> GetAsync(Guid id, RegistryDbContext db, ComplianceContext compliance, CancellationToken cancellationToken) =>
        await db.Agents.FindAsync([id], cancellationToken) is { } agent
            ? TypedResults.Ok(agent.ToResponse(compliance))
            : ApiProblems.NotFound("agent", id);

    /// <summary>
    /// Registers a new agent in Draft after validating its references.
    /// </summary>
    private static async Task<IResult> RegisterAsync(
        AgentRequest request,
        ClaimsPrincipal user,
        RegistryDbContext db,
        AgentRegistrar registrar,
        ComplianceContext compliance,
        CancellationToken cancellationToken)
    {
        var agent = await registrar.AddAsync(request, user.RequiredActorId(), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/v1/agents/{agent.Id}", agent.ToResponse(compliance));
    }

    /// <summary>
    /// Updates an agent's registration. Material and identity changes are only accepted in Draft; the sponsor and
    /// creation path never change here.
    /// </summary>
    private static async Task<IResult> UpdateAsync(
        Guid id,
        AgentRequest request,
        RegistryDbContext db,
        AgentReferenceValidator references,
        ComplianceContext compliance,
        AgentClassControl classControl,
        ClassCrossingControl classCrossing,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (await db.Agents.FindAsync([id], cancellationToken) is not { } agent) return ApiProblems.NotFound("agent", id);

        var definition = request.ToDefinition();
        await references.ValidateAsync(definition, agent.Id, cancellationToken);
        classCrossing.Apply(agent.ExternalKey, await references.ClassCrossingAsync(definition, compliance, cancellationToken));
        agent.Update(definition, compliance, clock.GetUtcNow(), classControl.Enforces(agent.ExternalKey, definition));
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(agent.ToResponse(compliance));
    }
}
