using System.Globalization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Observability.Web.Security;

/// <summary>
/// Ends a session when its access token expires, so the UI never calls the API with a stale token and a user removed
/// at the identity provider loses access within one token lifetime. The next request signs in again, silently while
/// the identity provider's own session lasts.
/// </summary>
public static class SessionLifetime
{
    /// <summary>Margin before expiry at which a token is treated as expired.</summary>
    public static readonly TimeSpan Skew = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Rejects the session when its token has expired or is missing.
    /// </summary>
    /// <param name="context">Cookie validation context.</param>
    /// <returns>A task.</returns>
    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var clock = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>();
        var expiresAt = context.Properties.GetTokenValue("expires_at");
        if (expiresAt is not null
            && DateTimeOffset.TryParse(expiresAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var expires)
            && expires - Skew > clock.GetUtcNow()
            && context.Properties.GetTokenValue("access_token") is not null)
            return;

        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }
}
