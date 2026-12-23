using Microsoft.AspNetCore.Mvc;
using Observability.Core.Health;
using Observability.Web.Api;

namespace Observability.Web.Pages.Health;

/// <summary>
/// Stack health: the latest vulnerability scan of every source (CI, each cluster), worst components first.
/// </summary>
/// <param name="api">The control-plane API.</param>
public sealed class IndexModel(ControlPlaneClient api) : UiPage(api)
{
    /// <summary>The page data.</summary>
    public StackHealth? Health { get; private set; }

    /// <summary>
    /// Loads the latest scans.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page.</returns>
    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var result = await Api.StackHealthAsync(cancellationToken);
        if (!result.Ok) return Failed(result);
        Health = result.Value;
        return Page();
    }
}
