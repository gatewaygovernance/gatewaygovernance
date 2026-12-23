using Microsoft.EntityFrameworkCore;
using Registry.Api.Controls;
using Registry.Contracts.Import;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Auditing;
using Registry.Infrastructure.Persistence;
using Registry.Infrastructure.Serialization;

namespace Registry.Api.Application.Import;

/// <summary>
/// Runs an idempotent, atomic bulk import for the registration campaign (RG-A01, RG-I01). Sections are applied in
/// dependency order (people, themes, vendors, agents). If any item fails, or the run is a dry run, nothing is saved.
/// Re-importing the same document reports every item as unchanged.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="compliance">Composed compliance rules.</param>
/// <param name="clock">Time source.</param>
/// <param name="classControl">The agent-class control.</param>
/// <param name="actor">Importing principal.</param>
/// <param name="classCrossing">The class-limits control.</param>
public sealed class ImportService(
    RegistryDbContext db, ComplianceContext compliance, TimeProvider clock, AgentClassControl classControl, IAuditActor actor, ClassCrossingControl classCrossing)
{
    /// <summary>
    /// Parses and applies an import document.
    /// </summary>
    /// <param name="document">YAML or JSON document text.</param>
    /// <param name="dryRun">When <c>true</c>, report what would change without saving.</param>
    /// <param name="maySyncPeople">Whether the caller may set people's sign-in identity and active status.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Counts per section and any errors.</returns>
    /// <exception cref="InvalidDataException">When the document cannot be parsed.</exception>
    public async Task<ImportResult> RunAsync(string document, bool dryRun, bool maySyncPeople, CancellationToken cancellationToken)
    {
        var parsed = YamlReader.Deserialize<ImportDocument>(document);
        var lookup = await ImportLookup.LoadAsync(db, cancellationToken);
        var now = clock.GetUtcNow();
        var errors = new List<string>();

        var directory = new DirectoryImporter(db, lookup, maySyncPeople);
        var vendors = new VendorImporter(db, lookup, compliance, now);
        var catalogKeys = (await db.McpServers.AsNoTracking().Select(s => s.Key).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        var agents = new AgentImporter(db, lookup, compliance, now, classControl, actor.ActorId, classCrossing, catalogKeys);

        var personCounts = ImportSection.Run("persons", parsed.Persons, p => p.Email, directory.ApplyPerson, errors);
        var themeCounts = ImportSection.Run("themes", parsed.Themes, t => t.Name, directory.ApplyTheme, errors);
        var vendorCounts = ImportSection.Run("vendors", parsed.Vendors, v => v.Name, vendors.Apply, errors);
        var agentCounts = ImportSection.Run("agents", parsed.Agents, a => a.ExternalKey, agents.Apply, errors);

        var apply = errors.Count == 0 && !dryRun;
        if (apply)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        else
        {
            db.ChangeTracker.Clear();
        }

        return new ImportResult(dryRun, apply, personCounts, themeCounts, vendorCounts, agentCounts, errors);
    }
}
