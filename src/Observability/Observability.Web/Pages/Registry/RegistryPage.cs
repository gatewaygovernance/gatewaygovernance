using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Observability.Web.Api;

namespace Observability.Web.Pages.Registry;

/// <summary>
/// A read-only page over the registry. A page has one main call, whose failure is the page's outcome, and supporting calls,
/// whose failure leaves their part empty with a message.
/// </summary>
/// <param name="registry">The registry.</param>
/// <param name="clock">Clock.</param>
public abstract class RegistryPage(RegistryClient registry, TimeProvider clock) : PageModel
{
    /// <summary>The registry.</summary>
    protected RegistryClient Registry => registry;

    /// <summary>When the page was read.</summary>
    public DateTimeOffset Now { get; } = clock.GetUtcNow();

    /// <summary>A message to show when a call failed.</summary>
    public string? Problem { get; private set; }

    /// <summary>
    /// The response to a failed main call. A 401 is shown, not answered with a new sign-in: the session ends before its
    /// tokens do, so signing in again would only repeat the refusal.
    /// </summary>
    /// <typeparam name="T">Value type.</typeparam>
    /// <param name="result">The failed call.</param>
    /// <returns>The response.</returns>
    protected IActionResult Failed<T>(ApiResult<T> result)
    {
        if (result.Status == HttpStatusCode.NotFound) return NotFound();
        Problem = Message(result);
        return Page();
    }

    /// <summary>
    /// A supporting call's value, or <c>null</c> with a message on the page.
    /// </summary>
    /// <typeparam name="T">Value type.</typeparam>
    /// <param name="call">The call.</param>
    /// <returns>The value.</returns>
    protected async Task<T?> OrProblem<T>(Task<ApiResult<T>> call) where T : class
    {
        var result = await call;
        if (result.Ok) return result.Value;
        Problem ??= Message(result);
        return null;
    }

    private static string? Message<T>(ApiResult<T> result) => result.Status switch
    {
        HttpStatusCode.Forbidden => "You need a registry role, such as Registry.Reader, to see this. If you were just given one, sign out and in again.",
        HttpStatusCode.Unauthorized => "The registry did not accept your sign-in. Check its audience and issuer settings.",
        _ => result.Problem,
    };
}
