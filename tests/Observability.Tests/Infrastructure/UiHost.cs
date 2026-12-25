using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Observability.Web.Api;
using Observability.Web.Pages;

namespace Observability.Tests.Infrastructure;

/// <summary>
/// The control-plane UI in process over an in-process control-plane API. The identity provider's metadata is static.
/// With <c>testSignIn</c>, a test scheme stands in for the completed OIDC sign-in: it signs in the user a request's
/// headers name, with roles, and a real API token for them, as the OIDC handler would have saved it. With a
/// <c>registry</c>, the registry pages are on, and users with a registry role hold a registry token.
/// </summary>
public sealed partial class UiHost(ObservabilityHost api, bool testSignIn = true, FakeRegistry? registry = null) : WebApplicationFactory<IndexModel>
{
    public const string ClientId = "control-plane-ui";
    public const string ApiScope = "api://observability/.default";
    public const string RegistryScope = "api://registry/.default";

    /// <summary>
    /// A browser-like client over HTTPS that keeps cookies and does not follow redirects, signed in as the subject.
    /// </summary>
    public HttpClient As(string? subject, params string[] roles)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        if (subject is not null)
        {
            client.DefaultRequestHeaders.Add(TestSignIn.UserHeader, subject);
            client.DefaultRequestHeaders.Add(TestSignIn.RolesHeader, string.Join(',', roles));
        }

        return client;
    }

    /// <summary>
    /// The anti-forgery token of a form on a page.
    /// </summary>
    public static string Antiforgery(string html) => AntiforgeryInput().Match(html) is { Success: true } match ? match.Groups[1].Value : throw new InvalidOperationException("No anti-forgery token on the page.");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ControlPlaneUi:ApiUrl", "https://api.observability.test");
        builder.UseSetting("ControlPlaneUi:Authority", ObservabilityHost.Issuer);
        builder.UseSetting("ControlPlaneUi:ClientId", ClientId);
        builder.UseSetting("ControlPlaneUi:ClientSecretFile", "/run/secrets/control-plane-ui");
        builder.UseSetting("ControlPlaneUi:ApiScope", ApiScope);
        if (registry is not null)
        {
            builder.UseSetting("ControlPlaneUi:RegistryUrl", "https://registry.test");
            builder.UseSetting("ControlPlaneUi:RegistryScope", RegistryScope);
        }

        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient<ControlPlaneClient>().ConfigurePrimaryHttpMessageHandler(() => api.Server.CreateHandler());
            if (registry is not null) services.AddHttpClient<RegistryClient>().ConfigurePrimaryHttpMessageHandler(() => registry);
            services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, oidc => oidc.Configuration = new OpenIdConnectConfiguration
            {
                Issuer = ObservabilityHost.Issuer,
                AuthorizationEndpoint = $"{ObservabilityHost.Issuer}/authorize",
                TokenEndpoint = $"{ObservabilityHost.Issuer}/token",
                EndSessionEndpoint = $"{ObservabilityHost.Issuer}/logout",
            });
            if (!testSignIn) return;
            services.AddSingleton(api.Tokens);
            services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestSignIn>(TestSignIn.SchemeName, _ => { });
            services.Configure<AuthenticationOptions>(auth =>
            {
                auth.DefaultScheme = TestSignIn.SchemeName;
                auth.DefaultChallengeScheme = TestSignIn.SchemeName;
            });
        });
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryInput();

    /// <summary>
    /// The signed-in user of a request, with the tokens sign-in would have saved.
    /// </summary>
    private sealed class TestSignIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, Platform.Testing.TestIssuer issuer)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Test";
        public const string UserHeader = "X-Test-User";
        public const string RolesHeader = "X-Test-Roles";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers[UserHeader].FirstOrDefault() is not { } subject) return Task.FromResult(AuthenticateResult.NoResult());
            var roles = (Request.Headers[RolesHeader].FirstOrDefault() ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries);
            var claims = new List<Claim> { new("sub", subject), new("name", subject) };
            claims.AddRange(roles.Select(r => new Claim("roles", r)));
            var properties = new AuthenticationProperties();
            properties.StoreTokens(
            [
                new AuthenticationToken { Name = "access_token", Value = issuer.Token(subject, ObservabilityHost.Audience, new Dictionary<string, object> { ["roles"] = roles }) },
                new AuthenticationToken { Name = "expires_at", Value = DateTimeOffset.UtcNow.AddMinutes(10).ToString("o") },
                .. roles.Any(r => r.StartsWith("Registry.", StringComparison.Ordinal))
                    ? new[] { new AuthenticationToken { Name = Observability.Web.Security.RegistryToken.Name, Value = $"registry-token-of-{subject}" } }
                    : [],
            ]);
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName, "name", "roles"));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, properties, SchemeName)));
        }
    }
}

/// <summary>
/// Header helpers.
/// </summary>
internal static class Headers
{
    /// <summary>
    /// A response header's values joined, or empty.
    /// </summary>
    public static string Get(this HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values) ? string.Join(", ", values) : string.Empty;

    /// <summary>
    /// The Cache-Control header as sent.
    /// </summary>
    public static string CacheControl(this HttpResponseMessage response) => response.Headers.CacheControl?.ToString() ?? string.Empty;
}
