using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Registry.Api.Security;
using Registry.Domain.Agents;
using Registry.Domain.Common;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application;

/// <summary>
/// Applies the approver separation of duties (<see cref="AgentGuards.ForApprover"/>) to approvals made through the API:
/// contracts, break-glass grants, risk assessments and recertifications.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="caller">Resolves the caller's person record.</param>
public sealed class ApproverSeparation(RegistryDbContext db, CallerResolver caller)
{
    /// <summary>
    /// Refuses the caller as approver of anything about the agent when they registered or sponsor it, or have no
    /// person record.
    /// </summary>
    /// <param name="agentId">Agent concerned.</param>
    /// <param name="user">Caller.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="DomainRuleException">When separation of duties is not met.</exception>
    public async Task EnsureAsync(Guid agentId, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId, cancellationToken)
                    ?? throw new DomainRuleException("agent.not_found", $"Agent '{agentId}' does not exist.");
        DomainRuleException.ThrowIfAny(AgentGuards.ForApprover(agent, user.RequiredActorId(), await caller.PersonIdAsync(user, cancellationToken)));
    }
}
