using System.Security.Claims;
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
/// Lifecycle transitions for agents (<c>POST /v1/agents/{id}/transitions</c>). Approval, activation and suspension
/// require the Approver role. Retirement has its own process (<c>POST /v1/agents/{id}/retirement</c>, Admin); asking for
/// it here is refused. Guards are evaluated by the domain against the active profiles, including separation of duties
/// against the caller.
/// </summary>
public static class AgentTransitionEndpoints
{
    /// <summary>
    /// Maps the transition endpoint.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapAgentTransitionEndpoints(this RouteGroupBuilder v1) =>
        v1.MapPost("/agents/{id:guid}/transitions", TransitionAsync)
            .WithTags("Agents")
            .RequireAuthorization(RegistryPolicies.Approve);

    /// <summary>
    /// Moves the agent to the requested state, returning 422 with every unmet guard when blocked.
    /// </summary>
    private static async Task<IResult> TransitionAsync(
        Guid id,
        TransitionRequest request,
        ClaimsPrincipal user,
        RegistryDbContext db,
        GuardContextLoader guards,
        CallerResolver caller,
        StackConformanceControl stack,
        TimeProvider clock,
        ComplianceContext compliance,
        CancellationToken cancellationToken)
    {
        if (request.Target == LifecycleState.Retired && !user.IsInRole(RegistryRoles.Admin))
        {
            return ApiProblems.Forbidden($"Retiring an agent requires the {RegistryRoles.Admin} role.");
        }

        if (await db.Agents.FindAsync([id], cancellationToken) is not { } agent) return ApiProblems.NotFound("agent", id);

        if (request.Target == LifecycleState.Active) DomainRuleException.ThrowIfAny(stack.AgentViolations(agent, clock.GetUtcNow()));
        var context = await guards.LoadAsync(agent, cancellationToken) with
        {
            ActorId = user.RequiredActorId(),
            ActorPersonId = await caller.PersonIdAsync(user, cancellationToken),
        };
        agent.TransitionTo(EnumMapper.Map<DomainAgents.LifecycleState>(request.Target), context, request.Reason);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(agent.ToResponse(compliance));
    }
}
