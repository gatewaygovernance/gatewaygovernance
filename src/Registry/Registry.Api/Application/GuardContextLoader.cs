using Microsoft.EntityFrameworkCore;
using Registry.Domain.Agents;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application;

/// <summary>
/// Loads the evidence lifecycle guards need (latest risk assessment, attestations, vendors) for one or many agents
/// with a fixed number of queries, so transitions and the completeness report share one loading path.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="compliance">Composed compliance rules.</param>
/// <param name="clock">Time source.</param>
public sealed class GuardContextLoader(RegistryDbContext db, ComplianceContext compliance, TimeProvider clock)
{
    /// <summary>
    /// Loads the guard context for one agent.
    /// </summary>
    /// <param name="agent">Agent to evaluate.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The guard context.</returns>
    public async Task<GuardContext> LoadAsync(Agent agent, CancellationToken cancellationToken) =>
        (await LoadManyAsync([agent], cancellationToken))[agent.Id];

    /// <summary>
    /// Loads guard contexts for many agents in three queries.
    /// </summary>
    /// <param name="agents">Agents to evaluate.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Guard context per agent id.</returns>
    public async Task<IReadOnlyDictionary<Guid, GuardContext>> LoadManyAsync(IReadOnlyCollection<Agent> agents, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var agentIds = agents.Select(a => a.Id).ToList();
        var vendorIds = agents.SelectMany(a => a.VendorIds).Distinct().ToList();

        var assessments = await db.RiskAssessments.Where(r => agentIds.Contains(r.AgentId)).ToListAsync(cancellationToken);
        var attestations = await db.Attestations.Where(a => agentIds.Contains(a.AgentId)).ToListAsync(cancellationToken);
        var vendors = await db.Vendors.Where(v => vendorIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, cancellationToken);

        var latestAssessment = assessments
            .GroupBy(r => r.AgentId)
            .ToDictionary(g => g.Key, g => g.MaxBy(r => r.AssessedAt));
        var attestationsByAgent = attestations.ToLookup(a => a.AgentId);

        return agents.ToDictionary(
            a => a.Id,
            a => new GuardContext(
                compliance,
                latestAssessment.GetValueOrDefault(a.Id),
                attestationsByAgent[a.Id].ToList(),
                vendors,
                now));
    }
}
