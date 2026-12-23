using Microsoft.EntityFrameworkCore;
using Registry.Contracts.Agents;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Persistence;
using DomainAgents = Registry.Domain.Agents;

namespace Registry.Api.Application.Lifecycle;

/// <summary>
/// One pass of the lifecycle rules (LC-03, SP-03, SP-05, LC-02): schedules agents that have no dates yet, suspends
/// agents past expiry or recertification, suspends agents whose departed sponsor was not reassigned in time and revokes
/// their credentials, and resumes retirements. Each agent saves on its own, so one conflict or failure skips only that
/// agent until the next pass. The pass is recorded in the audit trail.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="compliance">Composed compliance rules.</param>
/// <param name="retirement">Retirement process.</param>
/// <param name="revoker">Credential revoker.</param>
/// <param name="clock">Time source.</param>
/// <param name="logger">Logger.</param>
public sealed class LifecycleSweep(
    RegistryDbContext db, ComplianceContext compliance, RetirementProcess retirement, CredentialRevoker revoker, TimeProvider clock, ILogger<LifecycleSweep> logger)
{
    /// <summary>
    /// Runs one pass.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What it did.</returns>
    public async Task<LifecycleSweepReport> RunAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var rules = compliance.Lifecycle;
        var scheduled = await ForEachAsync(
            db.Agents.Where(a => a.LifecycleState == DomainAgents.LifecycleState.Active && a.RecertificationDueAt == null && a.ExpiresAt == null),
            agent => Task.FromResult(agent.ScheduleIfUnscheduled(rules, now)),
            cancellationToken);
        var lapsed = await ForEachAsync(
            db.Agents.Where(a => a.LifecycleState == DomainAgents.LifecycleState.Active && (a.ExpiresAt <= now || a.RecertificationDueAt <= now)),
            agent => Task.FromResult(agent.SuspendForLifecycle(agent.ExpiresAt <= now ? "expired" : "recertification overdue", now)),
            cancellationToken);
        var vacancies = await ForEachAsync(
            db.Agents.Where(a => a.SponsorVacantSince != null && a.SponsorReassignmentDueAt <= now
                                 && a.LifecycleState != DomainAgents.LifecycleState.Retired && a.LifecycleState != DomainAgents.LifecycleState.Retiring),
            agent => SuspendForVacancyAsync(agent, now, cancellationToken),
            cancellationToken);
        var retired = await ForEachAsync(
            db.Agents.Where(a => a.LifecycleState == DomainAgents.LifecycleState.Retiring),
            agent => retirement.AdvanceAsync(agent, cancellationToken),
            cancellationToken);

        var deadPaths = await db.Agents.AsNoTracking()
            .Where(a => a.LifecycleState == DomainAgents.LifecycleState.Active && a.SponsorVacantSince != null)
            .Select(a => a.Escalation)
            .ToListAsync(cancellationToken);
        var report = new LifecycleSweepReport(now, scheduled, lapsed, vacancies, retired, deadPaths.Count(routes => !routes.Any(r => r.Severity == "critical")));
        await db.RecordAsync("LifecycleSweep", now.ToString("O"), "ran", report, cancellationToken);
        return report;
    }

    /// <summary>
    /// Suspends an agent whose sponsor was not reassigned in time and revokes the suspended identities' credentials.
    /// </summary>
    private async Task<bool> SuspendForVacancyAsync(DomainAgents.Agent agent, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var identity in agent.SuspendForVacancy(now)) await revoker.RevokeAsync(agent, identity, CredentialRevoker.SponsorDeparture, now, cancellationToken);
        return db.ChangeTracker.HasChanges();
    }

    /// <summary>
    /// Applies a step to each matching agent, saving after each, and counts the agents it changed. A failure is logged
    /// and leaves that agent for the next pass.
    /// </summary>
    private async Task<int> ForEachAsync(IQueryable<DomainAgents.Agent> query, Func<DomainAgents.Agent, Task<bool>> step, CancellationToken cancellationToken)
    {
        var ids = await query.Select(a => a.Id).ToListAsync(cancellationToken);
        var count = 0;
        foreach (var id in ids)
        {
            try
            {
                db.ChangeTracker.Clear();
                if (await db.Agents.FindAsync([id], cancellationToken) is not { } agent) continue;
                if (!await step(agent)) continue;
                await db.SaveChangesAsync(cancellationToken);
                count++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Lifecycle sweep failed for agent {AgentId}; it is retried on the next pass.", id);
            }
        }

        db.ChangeTracker.Clear();
        return count;
    }
}
