using Microsoft.EntityFrameworkCore;
using Registry.Domain.Contracts;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application.Lifecycle;

/// <summary>
/// The grants in force for agents, from each agent's enforceable contract version, as <c>persona/server/tool</c>
/// strings for recertification and the sponsor view.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="clock">Time source.</param>
public sealed class AgentGrantsQuery(RegistryDbContext db, TimeProvider clock)
{
    /// <summary>
    /// Returns the grants in force per agent.
    /// </summary>
    /// <param name="agentIds">Agents.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Grants per agent id; agents without an enforceable contract have none.</returns>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> InForceAsync(IReadOnlyCollection<Guid> agentIds, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var ids = agentIds.ToList();
        var approved = await db.AccessContracts.AsNoTracking()
            .Where(c => ids.Contains(c.AgentId) && c.Status == ContractStatus.Approved)
            .ToListAsync(cancellationToken);
        var enforceable = approved.Where(c => c.IsEnforceableAt(now))
            .GroupBy(c => c.AgentId)
            .ToDictionary(g => g.Key, g => g.MaxBy(c => c.Version)!);
        return ids.ToDictionary(
            id => id,
            id => (IReadOnlyList<string>)(enforceable.TryGetValue(id, out var contract)
                ? contract.Grants.Select(g => $"{g.Persona}/{g.ServerKey}/{g.ToolName}").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()
                : []));
    }
}
