namespace Observability.Web.Security;

/// <summary>
/// Response headers for pages that show trace data: a content security policy that allows no script and only the
/// UI's own styles, no framing, no referrer, and no caching anywhere between the server and the browser.
/// </summary>
/// <param name="next">Next middleware.</param>
/// <param name="authority">Identity provider origin, the one other place a form may lead (sign-out).</param>
public sealed class SecurityHeaders(RequestDelegate next, string authority)
{
    private readonly string _policy =
        $"default-src 'none'; style-src 'self'; img-src 'self'; form-action 'self' {authority}; frame-ancestors 'none'; base-uri 'none'";

    /// <summary>
    /// Adds the headers.
    /// </summary>
    /// <param name="context">HTTP context.</param>
    /// <returns>A task.</returns>
    public Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy = _policy;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Cross-Origin-Opener-Policy"] = "same-origin";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        headers.CacheControl = "no-store";
        return next(context);
    }
}
