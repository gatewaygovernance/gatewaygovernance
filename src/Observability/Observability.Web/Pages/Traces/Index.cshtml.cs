using Microsoft.AspNetCore.Mvc;
using Observability.Core.Model;
using Observability.Web.Api;

namespace Observability.Web.Pages.Traces;

/// <summary>
/// Trace search by any captured dimension (OB-F11, CP-F07).
/// </summary>
/// <param name="api">The control-plane API.</param>
public sealed class SearchModel(ControlPlaneClient api) : UiPage(api)
{
    /// <summary>The search fields given.</summary>
    public IReadOnlyDictionary<string, string> Query { get; private set; } = new Dictionary<string, string>();

    /// <summary>Matching traces, once a search ran.</summary>
    public IReadOnlyList<TraceSummary>? Traces { get; private set; }

    /// <summary>
    /// Searches when any field is given.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page.</returns>
    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        Query = ControlPlaneClient.SearchFields
            .Select(f => (Field: f, Value: Request.Query[f].FirstOrDefault()?.Trim()))
            .Where(p => !string.IsNullOrEmpty(p.Value))
            .ToDictionary(p => p.Field, p => p.Value!, StringComparer.Ordinal);
        if (Query.Count == 0) return Page();

        var result = await Api.SearchAsync(Query, cancellationToken);
        if (!result.Ok) return Failed(result);
        Traces = result.Value;
        return Page();
    }
}
