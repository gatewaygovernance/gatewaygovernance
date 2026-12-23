using System.Diagnostics;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Observability.Web.Pages;

/// <summary>
/// The error page: a request id to quote, never the exception.
/// </summary>
public sealed class ErrorModel : PageModel
{
    /// <summary>Request id.</summary>
    public string RequestId => Activity.Current?.TraceId.ToString() ?? HttpContext.TraceIdentifier;
}
