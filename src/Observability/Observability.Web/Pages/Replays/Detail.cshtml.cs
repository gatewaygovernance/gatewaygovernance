using Microsoft.AspNetCore.Mvc;
using Observability.Core.Replay;
using Observability.Web.Api;

namespace Observability.Web.Pages.Replays;

/// <summary>
/// The comparison view of a replay (OB-F15): the original and the replayed turn side by side, the harness scores,
/// links to both traces, and the masked text of both for the content role.
/// </summary>
/// <param name="api">The control-plane API.</param>
public sealed class DetailModel(ControlPlaneClient api) : UiPage(api)
{
    /// <summary>The comparison.</summary>
    public ReplayComparison? Comparison { get; private set; }

    /// <summary>
    /// Loads the comparison.
    /// </summary>
    /// <param name="replayId">Replay.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page.</returns>
    public async Task<IActionResult> OnGetAsync(Guid replayId, CancellationToken cancellationToken)
    {
        var result = await Api.ComparisonAsync(replayId, cancellationToken);
        if (!result.Ok) return Failed(result);
        Comparison = result.Value;
        return Page();
    }
}
