using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Registry.Domain.Compliance;
using Registry.Domain.Personas;
using Registry.Infrastructure.Persistence;
using Registry.Infrastructure.Serialization;

namespace Registry.Infrastructure.Compliance;

/// <summary>
/// Records the active compliance profiles in the database at startup. Content changes and (de)activations are
/// written through the audited context, giving a history of which rules were in force.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="compliance">The composed active profiles.</param>
/// <param name="clock">Time source.</param>
public sealed class ComplianceProfileSynchronizer(RegistryDbContext db, ComplianceContext compliance, TimeProvider clock)
{
    /// <summary>
    /// Upserts a record per active profile and deactivates records for profiles no longer active.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task SynchronizeAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var records = await db.ComplianceProfiles.ToDictionaryAsync(r => r.ProfileId, cancellationToken);
        var activeIds = compliance.Profiles.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);

        foreach (var profile in compliance.Profiles)
        {
            if (!records.TryGetValue(profile.Id, out var record))
            {
                record = new ComplianceProfileRecord(profile.Id);
                db.ComplianceProfiles.Add(record);
            }

            var content = RegistryJson.Serialize(profile);
            record.Apply(profile.Name, profile.Version, content, Hash(content), active: true, now);
        }

        foreach (var stale in records.Values.Where(r => r.Active && !activeIds.Contains(r.ProfileId)))
        {
            stale.Deactivate(now);
        }

        await SeedPersonasAsync(now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Creates a persona record, flagged for review, for every persona an active profile lists that has none yet
    /// (ADR-0012 decision 11). It reaches the regulated categories of the profiles that list it, so existing contracts
    /// keep validating.
    /// </summary>
    private async Task SeedPersonasAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var existing = await db.Personas.Select(p => p.Id).ToHashSetAsync(StringComparer.Ordinal, cancellationToken);
        var listed = compliance.Profiles
            .SelectMany(profile => profile.Personas.Select(persona => (Persona: persona, Categories: profile.DataCategories.Where(c => c.Regulated).Select(c => c.Id))))
            .GroupBy(p => p.Persona, StringComparer.Ordinal)
            .Where(g => !existing.Contains(g.Key));
        foreach (var persona in listed)
        {
            db.Personas.Add(Persona.FromProfile(persona.Key, persona.SelectMany(p => p.Categories), now));
        }
    }

    /// <summary>
    /// Returns the lower-case hex SHA-256 of the content.
    /// </summary>
    private static string Hash(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
}
