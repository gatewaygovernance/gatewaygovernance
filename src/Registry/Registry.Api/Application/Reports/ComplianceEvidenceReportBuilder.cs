using Platform.Controls.Catalog;
using Microsoft.EntityFrameworkCore;
using Registry.Contracts.Reports;
using Registry.Domain.Agents;
using Registry.Domain.Catalog;
using Registry.Domain.Compliance;
using Registry.Domain.Contracts;
using Registry.Infrastructure.Auditing;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application.Reports;

/// <summary>
/// Produces per-profile compliance evidence: which controls map to which citations, who can reach each regulated
/// category through enforceable contracts, which servers run under passthrough exceptions, the retention and detector
/// configuration in force, and whether the audit chain is intact.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="compliance">Composed compliance rules.</param>
/// <param name="auditVerifier">Audit chain verifier.</param>
/// <param name="clock">Time source.</param>
public sealed class ComplianceEvidenceReportBuilder(
    RegistryDbContext db,
    ComplianceContext compliance,
    AuditChainVerifier auditVerifier,
    TimeProvider clock)
{
    /// <summary>
    /// Builds the report.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The evidence report.</returns>
    public async Task<ComplianceEvidenceReport> BuildAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var agents = await db.Agents.AsNoTracking()
            .Where(a => a.LifecycleState != LifecycleState.Retired)
            .Select(a => new { a.Id, a.SensitiveDataCategories })
            .ToListAsync(cancellationToken);
        var servers = await db.McpServers.AsNoTracking().Where(s => s.Status == ServerStatus.Active).ToListAsync(cancellationToken);
        var approved = await db.AccessContracts.AsNoTracking().Where(c => c.Status == ContractStatus.Approved).ToListAsync(cancellationToken);
        var enforceable = approved.Where(c => c.IsEnforceableAt(now)).GroupBy(c => c.AgentId).Select(g => g.MaxBy(c => c.Version)!).ToList();

        var categoryAccess = compliance.Categories.Values
            .Where(c => c.Regulated)
            .OrderBy(c => c.Id)
            .Select(category =>
            {
                var categoryServers = servers.Where(s => s.Capabilities.Any(c => c.SensitiveCategories(compliance).Contains(category.Id))).ToList();
                var categoryTools = categoryServers
                    .SelectMany(s => s.Capabilities.Where(c => c.SensitiveCategories(compliance).Contains(category.Id)).Select(c => (s.Key, c.Kind, c.Name)))
                    .ToHashSet();
                return new CategoryAccessEvidence(
                    category.Id,
                    agents.Count(a => a.SensitiveDataCategories.Contains(category.Id)),
                    enforceable.Count(c => c.Grants.Any(g => categoryTools.Contains((g.ServerKey, g.Kind, g.ToolName)))),
                    categoryServers.Count,
                    categoryServers.Count(s => s.Forwarding == CredentialForwarding.PassthroughMtls));
            })
            .ToList();

        return new ComplianceEvidenceReport(
            now,
            compliance.Profiles.Select(p => new ProfileEvidence(
                p.Id,
                p.Name,
                p.Version,
                p.ControlCitations,
                p.DataCategories.Where(c => c.Regulated).Select(c => c.Id).ToList())).ToList(),
            compliance.Retention.MinimumYears,
            compliance.Retention.Immutable,
            compliance.Detectors.ToDictionary(d => d.Key, d => d.Value.ToString().ToLowerInvariant()),
            categoryAccess,
            (await auditVerifier.VerifyAsync(cancellationToken)).Intact,
            References());
    }

    /// <summary>
    /// Returns the NIST references of the controls the active profiles cite.
    /// </summary>
    private Dictionary<string, ControlReference> References() =>
        compliance.Profiles.SelectMany(p => p.ControlCitations.Keys).Distinct(StringComparer.Ordinal)
            .Select(ControlCatalog.Find).OfType<CatalogEntry>()
            .ToDictionary(e => e.Key, e => new ControlReference(e.References, e.Fit.ToString().ToLowerInvariant()), StringComparer.Ordinal);
}
