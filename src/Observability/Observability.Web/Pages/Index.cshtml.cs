using Microsoft.AspNetCore.Mvc;
using Observability.Core.Directory;
using Observability.Web.Api;

namespace Observability.Web.Pages;

/// <summary>
/// The agents the user may see.
/// </summary>
/// <param name="api">The control-plane API.</param>
public sealed class IndexModel(ControlPlaneClient api) : UiPage(api)
{
    /// <summary>Visible agents.</summary>
    public IReadOnlyList<AgentProfile>? Agents { get; private set; }

    /// <summary>
    /// Loads the agents.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page.</returns>
    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var result = await Api.AgentsAsync(cancellationToken);
        if (!result.Ok) return Failed(result);
        Agents = result.Value;
        return Page();
    }
}
