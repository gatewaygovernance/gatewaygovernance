using Microsoft.AspNetCore.Mvc;
using Observability.Core.Model;
using Observability.Web.Api;

namespace Observability.Web.Pages.Traces;

/// <summary>
/// A trace's captured, masked content (OB-S02): the API checks the content role and audits every view.
/// </summary>
/// <param name="api">The control-plane API.</param>
public sealed class ContentModel(ControlPlaneClient api) : UiPage(api)
{
    /// <summary>The trace.</summary>
    public string TraceId { get; private set; } = string.Empty;

    /// <summary>Content per span.</summary>
    public IReadOnlyList<SpanContentView>? Spans { get; private set; }

    /// <summary>
    /// Loads the content.
    /// </summary>
    /// <param name="traceId">Trace.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page.</returns>
    public async Task<IActionResult> OnGetAsync(string traceId, CancellationToken cancellationToken)
    {
        TraceId = traceId;
        var result = await Api.ContentAsync(traceId, cancellationToken);
        if (!result.Ok) return Failed(result);
        Spans = result.Value;
        return Page();
    }
}
