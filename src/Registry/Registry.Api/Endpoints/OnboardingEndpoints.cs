using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Registry.Api.Application;
using Registry.Api.Mapping;
using Registry.Api.Security;
using Registry.Contracts.Agents;
using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Persistence;
using DomainAgents = Registry.Domain.Agents;

namespace Registry.Api.Endpoints;

/// <summary>
/// One-call onboarding (ID-F01, RG-I01, ADR-0012 decision 3): registers an agent with its sponsor and identities and
/// issues a gateway key for one identity, in one transaction. Identity administrators only, because it issues keys.
/// Idempotent by external key: a repeat returns the registered agent and issues a key only if the identity holds no
/// usable one, so a retry never leaves two live keys.
/// </summary>
public static class OnboardingEndpoints
{
    /// <summary>
    /// Maps <c>POST /v1/agents/onboard</c>.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapOnboardingEndpoints(this RouteGroupBuilder v1) =>
        v1.MapPost("/agents/onboard", OnboardAsync).WithTags("Agents").RequireAuthorization(RegistryPolicies.IdentityAdmin);

    /// <summary>
    /// Registers the agent if new, then issues a key unless the identity already holds a usable one.
    /// </summary>
    private static async Task<IResult> OnboardAsync(
        OnboardRequest request,
        ClaimsPrincipal user,
        RegistryDbContext db,
        AgentRegistrar registrar,
        ComplianceContext compliance,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var actor = user.RequiredActorId();
        var now = clock.GetUtcNow();
        var environment = EnumText.Parse<DomainAgents.EnvironmentType>(request.Environment ?? "prod", "environment");

        var agent = await db.Agents.FirstOrDefaultAsync(a => a.ExternalKey == request.Agent.ExternalKey, cancellationToken);
        var created = agent is null;
        if (agent is null)
        {
            agent = await registrar.AddAsync(request.Agent, actor, cancellationToken);
        }
        else if (agent.SponsorId != request.Agent.SponsorId)
        {
            throw new DomainRuleException("agent.onboard_conflict", $"Agent '{agent.ExternalKey}' is already registered with another sponsor.");
        }

        var hasKey = !created && await db.GatewayCredentials.AnyAsync(
            c => c.AgentId == agent.Id && c.EnvironmentType == environment && c.RevokedAt == null && c.ExpiresAt > now, cancellationToken);
        var credential = hasKey ? null : GatewayCredentialEndpoints.Issue(db, agent, environment, request.CredentialLifetimeDays, actor, now);
        await db.SaveChangesAsync(cancellationToken);

        var response = new OnboardResponse(agent.ToResponse(compliance), created, credential);
        return created ? TypedResults.Created($"/v1/agents/{agent.Id}", response) : TypedResults.Ok(response);
    }
}
