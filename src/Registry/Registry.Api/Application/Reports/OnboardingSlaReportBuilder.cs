using Microsoft.EntityFrameworkCore;
using Registry.Contracts.Reports;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application.Reports;

/// <summary>
/// Measures MCP server onboarding time from registration merge to activation (MG-O03, objective: 60 minutes).
/// </summary>
/// <param name="db">Registry database context.</param>
public sealed class OnboardingSlaReportBuilder(RegistryDbContext db)
{
    /// <summary>Onboarding objective in minutes.</summary>
    public const int ObjectiveMinutes = 60;

    /// <summary>
    /// Builds the report over every server that has both a merge and an activation time.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The report.</returns>
    public async Task<OnboardingSlaReport> BuildAsync(CancellationToken cancellationToken)
    {
        var servers = await db.McpServers.AsNoTracking()
            .Where(s => s.MergedAt != null && s.ActivatedAt != null)
            .Select(s => new { s.Key, MergedAt = s.MergedAt!.Value, ActivatedAt = s.ActivatedAt!.Value })
            .ToListAsync(cancellationToken);

        var entries = servers
            .Select(s =>
            {
                var minutes = (s.ActivatedAt - s.MergedAt).TotalMinutes;
                return new OnboardingSlaEntry(s.Key, s.MergedAt, s.ActivatedAt, Math.Round(minutes, 1), minutes <= ObjectiveMinutes);
            })
            .OrderBy(e => e.ServerKey)
            .ToList();

        var withinPercent = entries.Count == 0 ? 100 : Math.Round(100.0 * entries.Count(e => e.WithinSlo) / entries.Count, 1);
        return new OnboardingSlaReport(ObjectiveMinutes, entries, withinPercent);
    }
}
