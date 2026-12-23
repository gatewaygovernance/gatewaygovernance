using Microsoft.EntityFrameworkCore;
using Registry.Contracts.Reports;
using Registry.Domain.Agents;
using Registry.Domain.Common;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application.Reports;

/// <summary>
/// Builds the registration-campaign completeness report (RG-A01). It runs the same lifecycle guards as real
/// transitions, so a blocker shown here is exactly what would stop the transition. Active agents are re-checked against
/// the activation guards to surface lapsed attestations or vendor agreements.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="loader">Guard evidence loader.</param>
public sealed class CompletenessReportBuilder(RegistryDbContext db, GuardContextLoader loader)
{
    /// <summary>
    /// Evaluates every non-retired agent.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The completeness report listing blocked agents.</returns>
    public async Task<CompletenessReport> BuildAsync(CancellationToken cancellationToken)
    {
        var agents = await db.Agents.AsNoTracking()
            .Where(a => a.LifecycleState != LifecycleState.Retired)
            .OrderBy(a => a.ExternalKey)
            .ToListAsync(cancellationToken);
        var contexts = await loader.LoadManyAsync(agents, cancellationToken);

        var blocked = agents
            .Select(agent => Evaluate(agent, contexts[agent.Id]))
            .OfType<AgentReadinessDto>()
            .ToList();

        return new CompletenessReport(agents.Count, agents.Count - blocked.Count, blocked);
    }

    /// <summary>
    /// Returns the agent's blockers for its next state, or <c>null</c> when it has none.
    /// </summary>
    private static AgentReadinessDto? Evaluate(Agent agent, GuardContext context)
    {
        var (nextState, violations) = agent.LifecycleState switch
        {
            LifecycleState.Draft => (LifecycleState.Approved, AgentGuards.ForApproval(agent, context)),
            _ => (LifecycleState.Active, AgentGuards.ForActivation(agent, context)),
        };

        if (violations.Count == 0) return null;

        return new AgentReadinessDto(
            agent.Id,
            agent.ExternalKey,
            agent.Name,
            agent.LifecycleState.ToString().ToLowerInvariant(),
            nextState.ToString().ToLowerInvariant(),
            violations.Select(ToBlocker).ToList());
    }

    /// <summary>
    /// Maps a guard violation to a report blocker.
    /// </summary>
    private static BlockerDto ToBlocker(GuardViolation violation) => new(violation.Code, violation.Message);
}
