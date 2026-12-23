using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Observability.Core.Security;
using Observability.Web.Api;

namespace Observability.Web.Pages;

/// <summary>
/// A page over the control-plane API: the client, what the user's roles allow, and how a failed call is shown.
/// </summary>
/// <param name="api">The control-plane API.</param>
public abstract class UiPage(ControlPlaneClient api) : PageModel
{
    /// <summary>The control-plane API.</summary>
    protected ControlPlaneClient Api => api;

    /// <summary>A message to show when a call failed.</summary>
    public string? Problem { get; protected set; }

    /// <summary>Whether the user may read captured content.</summary>
    public bool CanReadContent => User.IsInRole(ObservabilityRoles.ContentReader);

    /// <summary>Whether the user may replay traces.</summary>
    public bool CanReplay => CanReadContent && User.IsInRole(ObservabilityRoles.Replayer);

    /// <summary>
    /// The response to a failed call: not found as not found, an expired or refused token as a new sign-in, a
    /// missing role as access denied, anything else as a message on the page.
    /// </summary>
    /// <typeparam name="T">Value type.</typeparam>
    /// <param name="result">The failed call.</param>
    /// <returns>The response.</returns>
    protected IActionResult Failed<T>(ApiResult<T> result)
    {
        switch (result.Status)
        {
            case HttpStatusCode.NotFound:
                return NotFound();
            case HttpStatusCode.Unauthorized:
                return Challenge();
            case HttpStatusCode.Forbidden:
                return Forbid();
            default:
                Problem = result.Problem ?? $"The control-plane API answered {(int)result.Status}.";
                return Page();
        }
    }
}
