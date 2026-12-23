using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Registry.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Test-only authentication: the caller's subject and roles come from request headers, producing the same claim
/// shapes (<c>sub</c>, <c>roles</c>) as real Entra/Keycloak tokens. Requests without the user header are anonymous.
/// </summary>
/// <param name="options">Scheme options.</param>
/// <param name="logger">Logger factory.</param>
/// <param name="encoder">URL encoder.</param>
public sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    /// <summary>Scheme name.</summary>
    public const string SchemeName = "Test";

    /// <summary>Header carrying the caller's subject id.</summary>
    public const string UserHeader = "X-Test-User";

    /// <summary>Header carrying comma-separated role names.</summary>
    public const string RolesHeader = "X-Test-Roles";

    /// <summary>Header carrying comma-separated <c>amr</c> values; absent means password plus MFA.</summary>
    public const string AmrHeader = "X-Test-Amr";

    /// <summary>
    /// Builds a principal from the test headers.
    /// </summary>
    /// <returns>Success with the principal, or no result for anonymous requests.</returns>
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(UserHeader, out var user))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim> { new("sub", user.ToString()), new("preferred_username", user.ToString()) };
        var roles = Request.Headers[RolesHeader].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        claims.AddRange(roles.Select(role => new Claim("roles", role)));
        var methods = Request.Headers.TryGetValue(AmrHeader, out var amr) ? amr.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries) : ["pwd", "mfa"];
        claims.AddRange(methods.Select(method => new Claim("amr", method)));

        var identity = new ClaimsIdentity(claims, SchemeName, "preferred_username", "roles");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
