using Platform.Policy;

namespace Gateway.Policy.Authorization;

/// <summary>
/// One granted capability of the caller's persona: the grant, the hosting server and the pinned catalog entry.
/// </summary>
/// <typeparam name="T">Catalog entry type.</typeparam>
/// <param name="Grant">Authorizing grant.</param>
/// <param name="Server">Hosting server.</param>
/// <param name="Entry">Pinned catalog entry.</param>
public sealed record Granted<T>(PolicyGrantDto Grant, CatalogServerDto Server, T Entry)
    where T : ICatalogCapabilityDto;

/// <summary>
/// The one rule set that decides what an agent may see and use, for every capability kind (MG-F02, contract-authorization):
/// a grant of that kind for the caller's persona, unexpired (break-glass grants carry their own expiry), on a routable
/// server, naming an attested catalog entry whose data classes are all granted, and, for a non-production identity, not
/// touching a regulated category (nonprod-data, enforced again here behind the registry). Everything else is invisible.
/// </summary>
public static class GrantedCapabilities
{
    /// <summary>Separator between server key and capability name for colliding names.</summary>
    public const string NamespaceSeparator = "__";

    /// <summary>
    /// Resolves the caller's granted capabilities of one kind.
    /// </summary>
    /// <typeparam name="T">Catalog entry type.</typeparam>
    /// <param name="policy">Effective policy.</param>
    /// <param name="persona">Caller persona, or <c>null</c> (sees nothing).</param>
    /// <param name="now">Evaluation time.</param>
    /// <param name="kind">Capability kind.</param>
    /// <param name="entries">The server's catalog entries of that kind.</param>
    /// <returns>Granted capabilities, one per server and entry.</returns>
    public static IReadOnlyList<Granted<T>> Resolve<T>(EffectivePolicyDto policy, string? persona, DateTimeOffset now, string kind, Func<CatalogServerDto, IEnumerable<T>> entries)
        where T : ICatalogCapabilityDto
    {
        var servers = policy.Servers.ToDictionary(s => s.Key);
        return policy.Grants
            .Where(g => persona is not null && g.Persona == persona && (g.Kind ?? CapabilityKinds.Tool) == kind && (g.ExpiresAt is null || now < g.ExpiresAt))
            .Select(g => (Grant: g, Server: servers.GetValueOrDefault(g.ServerKey)))
            .Where(x => x.Server is not null)
            .Select(x => (x.Grant, Server: x.Server!, Entry: entries(x.Server!).FirstOrDefault(e => e.Name == x.Grant.ToolName)))
            .Where(x => x.Entry is not null && x.Entry.Attested && x.Entry.DataClasses.All(x.Grant.DataClasses.Contains))
            .Where(x => !IsRegulated(policy, x.Entry!))
            .Select(x => new Granted<T>(x.Grant, x.Server, x.Entry!))
            .DistinctBy(g => (g.Server.Key, g.Entry.Name))
            .ToList();
    }

    /// <summary>
    /// Whether a catalog entry touches a regulated category the agent's identity may not reach: any regulated category,
    /// for a non-production identity (nonprod-data).
    /// </summary>
    /// <param name="policy">Effective policy.</param>
    /// <param name="entry">Catalog entry.</param>
    /// <returns><c>true</c> when the entry must stay invisible.</returns>
    public static bool IsRegulated(EffectivePolicyDto policy, ICatalogCapabilityDto entry) =>
        policy.Environment != PolicyEnvironments.Production
        && entry.SensitiveCategories.Any(c => policy.Compliance?.RegulatedCategories?.Contains(c, StringComparer.Ordinal) == true);

    /// <summary>
    /// Assigns exposed names: the capability's own name, or <c>{server}__{name}</c> when two granted servers use the same
    /// name, so existing agents keep their names unless a collision forces a prefix (MG-A02). A name containing the
    /// separator could pass for another server's prefixed name, so it is never exposed; any exposed name that still
    /// occurs twice (server keys that bypassed registry validation) is withheld rather than guessed.
    /// </summary>
    /// <typeparam name="T">Catalog entry type.</typeparam>
    /// <param name="granted">Granted capabilities of one kind.</param>
    /// <returns>Capabilities by exposed name.</returns>
    public static IReadOnlyDictionary<string, Granted<T>> ByExposedName<T>(IEnumerable<Granted<T>> granted)
        where T : ICatalogCapabilityDto
    {
        var list = granted.Where(g => !g.Entry.Name.Contains(NamespaceSeparator, StringComparison.Ordinal)).ToList();
        var collisions = list.GroupBy(g => g.Entry.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        return list
            .GroupBy(g => collisions.Contains(g.Entry.Name) ? $"{g.Server.Key}{NamespaceSeparator}{g.Entry.Name}" : g.Entry.Name, StringComparer.Ordinal)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
    }
}
