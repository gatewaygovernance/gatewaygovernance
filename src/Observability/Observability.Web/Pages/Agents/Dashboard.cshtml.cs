using Microsoft.AspNetCore.Mvc;
using Observability.Core.Analytics;
using Observability.Web.Api;

namespace Observability.Web.Pages.Agents;

/// <summary>
/// One agent's dashboard pack: health, AI signals, cost and drift (OB-F06 to OB-F09).
/// </summary>
/// <param name="api">The control-plane API.</param>
public sealed class DashboardModel(ControlPlaneClient api) : UiPage(api)
{
    /// <summary>The dashboard.</summary>
    public AgentDashboard? Dashboard { get; private set; }

    /// <summary>
    /// Loads the dashboard.
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page.</returns>
    public async Task<IActionResult> OnGetAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var result = await Api.DashboardAsync(agentId, cancellationToken);
        if (!result.Ok) return Failed(result);
        Dashboard = result.Value;
        return Page();
    }
}
