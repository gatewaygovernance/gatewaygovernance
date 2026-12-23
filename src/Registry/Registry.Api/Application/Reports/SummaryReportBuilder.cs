using Microsoft.EntityFrameworkCore;
using Registry.Contracts.Reports;
using Registry.Domain.Agents;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application.Reports;

/// <summary>
/// Builds the inventory summary (RG-F04, RG-F05): agents by lifecycle state, sponsor, business theme (with hierarchy
/// roll-ups) and sensitive data category. Category names come from the active compliance profiles, so a HIPAA deployment
/// reports PHI-touching agents and a PCI deployment reports cardholder-data agents with no code change.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="compliance">Composed compliance rules.</param>
public sealed class SummaryReportBuilder(RegistryDbContext db, ComplianceContext compliance)
{
    /// <summary>
    /// Builds the report. Retired agents count only in the lifecycle-state breakdown and the total.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The summary report.</returns>
    public async Task<SummaryReport> BuildAsync(CancellationToken cancellationToken)
    {
        var agents = await db.Agents.AsNoTracking()
            .Select(a => new AgentFacts(a.LifecycleState, a.SponsorId, a.BusinessThemeId, a.SensitiveDataCategories))
            .ToListAsync(cancellationToken);
        var live = agents.Where(a => a.State != LifecycleState.Retired).ToList();
        var sponsorNames = await db.Persons.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.DisplayName, cancellationToken);
        var themes = new ThemeTree(await db.Themes.AsNoTracking().ToListAsync(cancellationToken));

        return new SummaryReport(
            agents.Count,
            live.Count(a => a.Categories.Any(compliance.IsRegulated)),
            Enum.GetValues<LifecycleState>()
                .Select(s => new CountDto(s.ToString().ToLowerInvariant(), s.ToString(), agents.Count(a => a.State == s)))
                .ToList(),
            live.GroupBy(a => a.SponsorId)
                .Select(g => new CountDto(g.Key.ToString(), sponsorNames.GetValueOrDefault(g.Key, "unknown"), g.Count()))
                .OrderByDescending(c => c.Count)
                .ToList(),
            ThemeCounts(themes, live),
            compliance.Categories.Values
                .OrderBy(c => c.Id)
                .Select(c => new CountDto(c.Id, c.Name, live.Count(a => a.Categories.Contains(c.Id))))
                .ToList(),
            compliance.Profiles.Select(p => p.Id).ToList());
    }

    /// <summary>
    /// Counts agents directly under each theme and under its whole subtree.
    /// </summary>
    private static List<ThemeCountDto> ThemeCounts(ThemeTree themes, IReadOnlyList<AgentFacts> agents) =>
        themes.Themes.Values
            .OrderBy(t => t.Name)
            .Select(t =>
            {
                var subtree = themes.SelfAndDescendants(t.Id);
                return new ThemeCountDto(
                    t.Id,
                    t.Name,
                    t.ParentThemeId,
                    agents.Count(a => a.ThemeId == t.Id),
                    agents.Count(a => subtree.Contains(a.ThemeId)));
            })
            .ToList();

    /// <summary>
    /// The agent fields the summary needs, projected in the query to avoid loading full aggregates.
    /// </summary>
    /// <param name="State">Lifecycle state.</param>
    /// <param name="SponsorId">Sponsor id.</param>
    /// <param name="ThemeId">Business theme id.</param>
    /// <param name="Categories">Sensitive data categories.</param>
    private sealed record AgentFacts(LifecycleState State, Guid SponsorId, Guid ThemeId, List<string> Categories);
}
