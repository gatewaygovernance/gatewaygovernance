using Microsoft.EntityFrameworkCore;
using Registry.Contracts.Agents;
using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Domain.People;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application.Lifecycle;

/// <summary>
/// A person's departure (SP-03, ADR-0012 decision 8): they can no longer hold roles, per-environment sponsorships they
/// held are removed, and each agent they sponsor starts the profile's reassignment timer. Shared by the deactivation
/// endpoint and the directory poll.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="compliance">Composed compliance rules.</param>
/// <param name="clock">Time source.</param>
public sealed class SponsorDeparture(RegistryDbContext db, ComplianceContext compliance, TimeProvider clock)
{
    /// <summary>
    /// Records the departure and saves.
    /// </summary>
    /// <param name="person">The tracked person.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The agents left without a sponsor, with their reassignment deadlines.</returns>
    public async Task<IReadOnlyList<SponsorVacancyDto>> DepartAsync(Person person, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        person.Deactivate(now);
        var deadline = BusinessDays.Add(now, compliance.Lifecycle.DepartureGrace);
        var agents = await db.Agents
            .Where(a => a.SponsorId == person.Id || a.Environments.Any(e => e.SponsorOverrideId == person.Id))
            .ToListAsync(cancellationToken);
        foreach (var agent in agents) agent.MarkPersonDeparted(person.Id, deadline, now);
        await db.SaveChangesAsync(cancellationToken);

        return agents.Where(a => a.SponsorId == person.Id && a.SponsorReassignmentDueAt is not null)
            .Select(a => new SponsorVacancyDto(a.Id, a.ExternalKey, a.SponsorReassignmentDueAt!.Value))
            .ToList();
    }
}
