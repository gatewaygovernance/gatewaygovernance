using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Observability.Web.Pages;

/// <summary>
/// Signs out of the UI and of the identity provider; only by a posted form, so another site cannot sign a user out.
/// </summary>
public sealed class SignoutModel : PageModel
{
    /// <summary>
    /// A plain visit goes home.
    /// </summary>
    /// <returns>A redirect.</returns>
    public IActionResult OnGet() => Redirect("/");

    /// <summary>
    /// Ends the session here and at the identity provider.
    /// </summary>
    /// <returns>The sign-out.</returns>
    public IActionResult OnPost() =>
        SignOut(new AuthenticationProperties { RedirectUri = "/" }, CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme);
}
