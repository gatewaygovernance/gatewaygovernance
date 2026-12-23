using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Registry.Contracts.Agents;
using Registry.Infrastructure.Persistence;
using Registry.Infrastructure.Reconciliation;
using DomainAgents = Registry.Domain.Agents;

namespace Registry.Api.Application.Lifecycle;

/// <summary>
/// Settings for the departure poll (<c>Lifecycle:DeparturePoll</c>).
/// </summary>
public sealed class DeparturePollOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Lifecycle:DeparturePoll";

    /// <summary>Whether the poll runs on a timer (needs directory read access). <c>POST /v1/lifecycle/departure-polls</c> runs it on demand.</summary>
    public bool Enabled { get; set; }

    /// <summary>Time between polls.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Only people from this identity provider are looked up; all people with a directory subject when unset.</summary>
    public string? IdentityProviderId { get; set; }

    /// <summary>
    /// Most departures one poll records. More at once suggests a directory or mapping fault rather than people leaving,
    /// so the poll records none and reports it.
    /// </summary>
    public int MaxDeparturesPerRun { get; set; } = 25;
}

/// <summary>
/// Finds sponsors who left without a deactivation reaching the registry (SP-03): each active person who sponsors a
/// live agent and has a directory subject is looked up, and a disabled or deleted account is recorded as a departure,
/// which starts the reassignment timer. A poll that would record more than <see cref="DeparturePollOptions.MaxDeparturesPerRun"/>
/// departures records none (fail safe against a misconfigured directory) and reports that it halted.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="directory">Person directory.</param>
/// <param name="departure">Departure recording.</param>
/// <param name="options">Poll settings.</param>
/// <param name="clock">Time source.</param>
/// <param name="logger">Logger.</param>
public sealed class DeparturePoll(
    RegistryDbContext db, IPersonDirectory directory, SponsorDeparture departure, IOptions<DeparturePollOptions> options, TimeProvider clock, ILogger<DeparturePoll> logger)
{
    /// <summary>
    /// Runs one poll.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What it found and did.</returns>
    public async Task<DeparturePollReport> RunAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var live = await db.Agents.AsNoTracking()
            .Where(a => a.LifecycleState != DomainAgents.LifecycleState.Retired)
            .ToListAsync(cancellationToken);
        var sponsors = live.Select(a => a.SponsorId).Concat(live.SelectMany(a => a.Environments.Select(e => e.SponsorOverrideId)).OfType<Guid>()).ToHashSet();
        var people = await db.Persons
            .Where(p => p.Active && p.IdentityProviderSubject != null && sponsors.Contains(p.Id))
            .Where(p => settings.IdentityProviderId == null || p.IdentityProviderId == settings.IdentityProviderId)
            .ToListAsync(cancellationToken);

        var departed = new List<Domain.People.Person>();
        foreach (var person in people)
        {
            if (await directory.FindAsync(person.IdentityProviderSubject!, cancellationToken) != PersonAccountState.Enabled) departed.Add(person);
        }

        if (departed.Count > settings.MaxDeparturesPerRun)
        {
            logger.LogError(
                "The departure poll found {Count} departed sponsors, above the limit of {Limit}; it recorded none. Check the directory and the people's subjects.",
                departed.Count, settings.MaxDeparturesPerRun);
            return new DeparturePollReport(clock.GetUtcNow(), people.Count, [], true);
        }

        foreach (var person in departed)
        {
            var vacancies = await departure.DepartAsync(person, cancellationToken);
            logger.LogWarning("Sponsor {PersonId} has left the directory; {Count} agent(s) need a new sponsor.", person.Id, vacancies.Count);
        }

        return new DeparturePollReport(clock.GetUtcNow(), people.Count, [.. departed.Select(p => p.Id)], false);
    }
}

/// <summary>
/// Runs <see cref="DeparturePoll"/> on a timer when enabled. A failed poll is logged and retried at the next interval.
/// </summary>
/// <param name="scopes">Scope factory.</param>
/// <param name="options">Poll settings.</param>
/// <param name="logger">Logger.</param>
public sealed class DeparturePollService(IServiceScopeFactory scopes, IOptions<DeparturePollOptions> options, ILogger<DeparturePollService> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;

        using var timer = new PeriodicTimer(options.Value.Interval);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<DeparturePoll>().RunAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "The departure poll failed; it runs again at the next interval.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
