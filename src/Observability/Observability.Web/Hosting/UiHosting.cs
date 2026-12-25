using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Observability.Core.Security;
using Observability.Web.Api;
using Observability.Web.Security;
using Platform.Configuration;
using Platform.Observability;
using StackExchange.Redis;

namespace Observability.Web.Hosting;

/// <summary>
/// Wires the control-plane UI (ADR-0023 decision 10): OpenID Connect sign-in with the workforce identity
/// provider (authorization code with PKCE), an encrypted session cookie holding the tokens on the server side, role
/// checks from the ID token's roles, the API client that forwards the user's token, and the security headers.
/// </summary>
public static class UiHosting
{
    /// <summary>Session cookie name; the <c>__Host-</c> prefix pins it to this host, HTTPS and path <c>/</c>.</summary>
    public const string SessionCookie = "__Host-gg-control-plane";

    /// <summary>Anti-forgery cookie name.</summary>
    public const string AntiforgeryCookie = "__Host-gg-antiforgery";

    /// <summary>Data-protection application name, shared by every replica.</summary>
    public const string ApplicationName = "gatewaygovernance-control-plane-ui";

    /// <summary>
    /// Adds the UI's dependencies.
    /// </summary>
    /// <param name="builder">Application builder.</param>
    /// <returns>The builder.</returns>
    public static WebApplicationBuilder AddControlPlaneUi(this WebApplicationBuilder builder)
    {
        builder.Configuration.AddPlatformSources();
        var services = builder.Services;
        var section = builder.Configuration.GetSection(UiOptions.SectionName);
        var ui = section.Get<UiOptions>() ?? new UiOptions();
        ui.Validate(builder.Environment.IsDevelopment());

        builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);
        services.Configure<UiOptions>(section);
        services.TryAddSingleton(TimeProvider.System);
        services.Configure<ForwardedHeadersOptions>(forwarded =>
        {
            forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            forwarded.KnownIPNetworks.Clear();
            forwarded.KnownProxies.Clear();
        });

        AddSignIn(services, ui);
        AddDataProtection(services, ui);
        services.AddAntiforgery(antiforgery =>
        {
            antiforgery.Cookie.Name = AntiforgeryCookie;
            antiforgery.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            antiforgery.Cookie.SameSite = SameSiteMode.Strict;
        });
        services.AddRazorPages(pages =>
        {
            pages.Conventions.AllowAnonymousToPage("/Denied");
            pages.Conventions.AllowAnonymousToPage("/Signout");
            pages.Conventions.AllowAnonymousToPage("/Error");
            if (!ui.RegistryEnabled) pages.Conventions.AddFolderRouteModelConvention("/Registry", page => page.Selectors.Clear());
        });

        services.AddHttpContextAccessor();
        services.AddTransient<UserTokenHandler>();
        services.AddHttpClient<ControlPlaneClient>(client =>
            {
                client.BaseAddress = new Uri(ui.ApiUrl.TrimEnd('/') + "/");
                client.Timeout = TimeSpan.FromMinutes(3);
            })
            .AddHttpMessageHandler<UserTokenHandler>();
        if (ui.RegistryEnabled)
        {
            services.AddTransient<RegistryTokenHandler>();
            services.AddHttpClient<RegistryClient>(client =>
                {
                    client.BaseAddress = new Uri(ui.RegistryUrl.TrimEnd('/') + "/");
                    client.Timeout = TimeSpan.FromSeconds(30);
                })
                .AddHttpMessageHandler<RegistryTokenHandler>();
        }

        services.AddHealthChecks();
        services.AddPlatformObservability(builder.Configuration, "control-plane-ui");
        return builder;
    }

    /// <summary>
    /// Maps the middleware and pages.
    /// </summary>
    /// <param name="app">Application.</param>
    /// <returns>The application.</returns>
    public static WebApplication UseControlPlaneUi(this WebApplication app)
    {
        var ui = app.Configuration.GetSection(UiOptions.SectionName).Get<UiOptions>()!;
        if (ui.TrustForwardedHeaders) app.UseForwardedHeaders();
        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler("/error");
            app.UseHsts();
        }

        app.UseMiddleware<SecurityHeaders>(new Uri(ui.Authority).GetLeftPart(UriPartial.Authority));
        app.UseStaticFiles();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/readyz").AllowAnonymous();
        app.MapRazorPages();
        return app;
    }

    /// <summary>
    /// Sign-in: an OIDC authorization code flow with PKCE and a confidential client, tokens saved in the encrypted
    /// session cookie, and roles from the ID token. Every page needs a control-plane read role; the API checks again.
    /// </summary>
    private static void AddSignIn(IServiceCollection services, UiOptions ui)
    {
        services.AddAuthentication(auth =>
            {
                auth.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                auth.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
            })
            .AddCookie(cookie =>
            {
                cookie.Cookie.Name = SessionCookie;
                cookie.Cookie.HttpOnly = true;
                cookie.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                cookie.Cookie.SameSite = SameSiteMode.Lax;
                cookie.ExpireTimeSpan = TimeSpan.FromHours(ui.SessionHours);
                cookie.SlidingExpiration = false;
                cookie.AccessDeniedPath = "/denied";
                cookie.Events.OnValidatePrincipal = SessionLifetime.ValidateAsync;
            })
            .AddOpenIdConnect(oidc =>
            {
                oidc.Authority = ui.Authority;
                oidc.RequireHttpsMetadata = ui.RequireHttpsMetadata;
                oidc.ClientId = ui.ClientId;
                oidc.ClientSecret = File.Exists(ui.ClientSecretFile) ? File.ReadAllText(ui.ClientSecretFile).Trim() : null;
                oidc.ResponseType = "code";
                oidc.UsePkce = true;
                oidc.SaveTokens = true;
                oidc.MapInboundClaims = false;
                oidc.GetClaimsFromUserInfoEndpoint = false;
                oidc.Scope.Clear();
                oidc.Scope.Add("openid");
                oidc.Scope.Add("profile");
                oidc.Scope.Add(ui.ApiScope);
                oidc.TokenValidationParameters.NameClaimType = "name";
                oidc.TokenValidationParameters.RoleClaimType = "roles";
                oidc.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
                oidc.NonceCookie.SecurePolicy = CookieSecurePolicy.Always;
                oidc.Events.OnAuthorizationCodeReceived = context =>
                {
                    ClientCredentials.AddAssertion(context.TokenEndpointRequest!, ui);
                    return Task.CompletedTask;
                };
                if (!ui.RegistryEnabled) return;
                if (ui.RefreshScope is { Length: > 0 } refresh) oidc.Scope.Add(refresh);
                oidc.Events.OnTicketReceived = context => RegistryToken.AddAsync(context, ui);
            });

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .RequireRole(ObservabilityRoles.Reader, ObservabilityRoles.Operator)
                .Build());
    }

    /// <summary>
    /// The key ring that encrypts the session cookie: in Redis, shared by every replica, outside development.
    /// </summary>
    private static void AddDataProtection(IServiceCollection services, UiOptions ui)
    {
        var protection = services.AddDataProtection().SetApplicationName(ApplicationName);
        if (ui.DataProtectionRedis is not { Length: > 0 } redis) return;
        var connection = new Lazy<ConnectionMultiplexer>(() => Platform.Connections.RedisConnections.Connect(redis));
        protection.PersistKeysToStackExchangeRedis(() => connection.Value.GetDatabase(), $"{ApplicationName}:keys");
        if (ui.DataProtectionCertificateFile is { Length: > 0 } certificate && File.Exists(certificate))
            protection.ProtectKeysWithCertificate(System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(certificate, null));
    }
}
