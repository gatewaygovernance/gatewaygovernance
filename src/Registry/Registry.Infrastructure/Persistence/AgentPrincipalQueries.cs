using Microsoft.EntityFrameworkCore;
using Registry.Domain.Agents;

namespace Registry.Infrastructure.Persistence;

/// <summary>
/// Resolves agents by identity principal. A principal belongs to one agent (registration and a database trigger keep it
/// so); should two agents still list it, the lookup fails closed and resolves to none.
/// </summary>
public static class AgentPrincipalQueries
{
    /// <summary>
    /// Returns the one agent that lists the principal.
    /// </summary>
    /// <param name="agents">Agents to search.</param>
    /// <param name="principalId">Identity principal.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The agent, or <c>null</c> when no agent or more than one lists the principal.</returns>
    public static async Task<Agent?> SingleByPrincipalAsync(this IQueryable<Agent> agents, string principalId, CancellationToken cancellationToken)
    {
        var matches = await agents.Where(a => a.Environments.Any(e => e.IdentityPrincipalId == principalId)).Take(2).ToListAsync(cancellationToken);
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>
    /// Returns the agents that list any of the principals, keyed by principal, leaving out any principal more than one
    /// agent lists.
    /// </summary>
    /// <param name="agents">Agents to search.</param>
    /// <param name="principalIds">Identity principals.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The owning agent per unambiguous principal.</returns>
    public static async Task<Dictionary<string, Agent>> OwnersByPrincipalAsync(this IQueryable<Agent> agents, IReadOnlyCollection<string> principalIds, CancellationToken cancellationToken)
    {
        var ids = principalIds.ToList();
        var matches = await agents.Where(a => a.Environments.Any(e => ids.Contains(e.IdentityPrincipalId))).ToListAsync(cancellationToken);
        return matches
            .SelectMany(a => a.Environments.Select(e => (e.IdentityPrincipalId, Agent: a)))
            .Where(p => ids.Contains(p.IdentityPrincipalId))
            .GroupBy(p => p.IdentityPrincipalId, StringComparer.Ordinal)
            .Where(g => g.Select(p => p.Agent.Id).Distinct().Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Agent, StringComparer.Ordinal);
    }
}
