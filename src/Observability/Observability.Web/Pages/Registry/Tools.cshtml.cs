using Microsoft.AspNetCore.Mvc;
using Observability.Web.Api;
using Registry.Contracts.Catalog;

namespace Observability.Web.Pages.Registry;

/// <summary>
/// The catalog: every MCP server with its owner and tools.
/// </summary>
/// <param name="registry">The registry.</param>
/// <param name="clock">Clock.</param>
public sealed class ToolsModel(RegistryClient registry, TimeProvider clock) : RegistryPage(registry, clock)
{
    /// <summary>Servers by key.</summary>
    public IReadOnlyList<McpServerResponse>? Servers { get; private set; }

    /// <summary>Names of people by id.</summary>
    public IReadOnlyDictionary<Guid, string> People { get; private set; } = new Dictionary<Guid, string>();

    /// <summary>
    /// Loads the catalog.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page.</returns>
    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var people = Registry.PeopleAsync(cancellationToken);
        var servers = await Registry.ServersAsync(cancellationToken);
        if (!servers.Ok) return Failed(servers);

        Servers = servers.Value;
        People = (await OrProblem(people))?.ToDictionary(p => p.Id, p => p.DisplayName) ?? [];
        return Page();
    }
}
