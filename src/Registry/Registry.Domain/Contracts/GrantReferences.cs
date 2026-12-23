using Registry.Domain.Catalog;
using Registry.Domain.Personas;

namespace Registry.Domain.Contracts;

/// <summary>
/// The registry records a set of grants refers to, loaded once for validation: the catalog servers they name and the
/// personas they target.
/// </summary>
/// <param name="Servers">Servers by catalog key.</param>
/// <param name="Personas">Personas by id.</param>
public sealed record GrantReferences(IReadOnlyDictionary<string, McpServer> Servers, IReadOnlyDictionary<string, Persona> Personas);
