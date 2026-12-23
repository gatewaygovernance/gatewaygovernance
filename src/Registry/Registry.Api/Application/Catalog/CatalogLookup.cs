using Microsoft.EntityFrameworkCore;
using Registry.Domain.Catalog;
using Registry.Domain.Contracts;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application.Catalog;

/// <summary>
/// Loads catalog servers by key for contract validation and policy building.
/// </summary>
/// <param name="db">Registry database context.</param>
public sealed class CatalogLookup(RegistryDbContext db)
{
    /// <summary>
    /// Loads the catalog servers and personas a set of grants references.
    /// </summary>
    /// <param name="grants">Grants.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The references (missing ones are simply absent).</returns>
    public async Task<GrantReferences> ForGrantsAsync(IEnumerable<ContractGrant> grants, CancellationToken cancellationToken)
    {
        var list = grants.ToList();
        var personaIds = list.Select(g => g.Persona.Trim()).Distinct().ToList();
        var servers = await ByKeysAsync(list.Select(g => g.ServerKey.Trim()), cancellationToken);
        var personas = await db.Personas.AsNoTracking().Where(p => personaIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, cancellationToken);
        return new GrantReferences(servers, personas);
    }

    /// <summary>
    /// Loads servers by key (read-only).
    /// </summary>
    /// <param name="keys">Catalog keys.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Servers keyed by catalog key.</returns>
    public Task<Dictionary<string, McpServer>> ByKeysAsync(IEnumerable<string> keys, CancellationToken cancellationToken)
    {
        var keyList = keys.Distinct().ToList();
        return db.McpServers.AsNoTracking().Where(s => keyList.Contains(s.Key)).ToDictionaryAsync(s => s.Key, cancellationToken);
    }
}
