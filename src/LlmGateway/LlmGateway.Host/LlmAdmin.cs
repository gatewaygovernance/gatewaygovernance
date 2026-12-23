using Platform.Controls.Catalog;
using LlmGateway.Pipeline.Routing;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Platform.Configuration.Hosting;
using Platform.Controls;
using Platform.Controls.Hosting;
using Platform.Controls.Model;
using Platform.Security.Authentication;

namespace LlmGateway.Host;

/// <summary>
/// Admin plane settings (<c>Admin</c> section). The plane is mapped only when <see cref="Port"/> is set and answers
/// only to requests received on that port's listener, exposed through an internal-only Service.
/// </summary>
public sealed class LlmAdminOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Admin";

    /// <summary>Port the admin endpoints answer on; 0 disables the admin plane.</summary>
    public int Port { get; set; }

    /// <summary>Token authority for administrators.</summary>
    public string Authority { get; set; } = string.Empty;

    /// <summary>Expected audience of admin tokens.</summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>Require HTTPS metadata (only disable for local development).</summary>
    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>Role an administrator must hold.</summary>
    public string RequiredRole { get; set; } = "LlmGateway.Admin";

    /// <summary>Accepted <c>amr</c> values proving MFA.</summary>
    public List<string> MfaMethods { get; set; } = [.. AuthenticationMethods.DefaultMfaMethods];
}

/// <summary>
/// The admin plane (admin-mfa): read-only views of the effective controls and the provider bindings (never their
/// credentials), for administrators who hold the admin role and prove MFA.
/// </summary>
public static class LlmAdmin
{
    /// <summary>Authentication scheme for administrators.</summary>
    public const string Scheme = "LlmGatewayAdmin";

    /// <summary>Authorization policy.</summary>
    public const string Policy = "llm-gateway.admin";

    /// <summary>admin-mfa: administrators prove MFA. No audit mode, like the MCP gateway's change endpoints.</summary>
    public const string AdminMfa = ControlKeys.AdminMfa;

    /// <summary>admin-mfa definition.</summary>
    public static ControlDefinition AdminMfaControl { get; } = new(AdminMfa, "Administrators prove MFA", SupportsAudit: false, []);

    /// <summary>
    /// Adds admin authentication, authorization and admin-port routing.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddLlmAdmin(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<LlmAdminOptions>(configuration.GetSection(LlmAdminOptions.SectionName));
        AdminSchemes.KeepOffTheDataPlane();
        services.AddAuthentication().AddJwtBearer(Scheme, _ => { });
        services.AddOptions<JwtBearerOptions>(Scheme).Configure<IOptions<LlmAdminOptions>>((jwt, admin) =>
        {
            jwt.Authority = admin.Value.Authority;
            jwt.Audience = admin.Value.Audience;
            jwt.RequireHttpsMetadata = admin.Value.RequireHttpsMetadata;
            jwt.MapInboundClaims = false;
            jwt.TokenValidationParameters.RoleClaimType = "roles";
        });
        services.AddAuthorizationBuilder().AddPolicy(Policy, policy => policy
            .AddAuthenticationSchemes(Scheme)
            .RequireAuthenticatedUser()
            .AddRequirements(new AdminRequirement()));
        services.AddAdminPortRouting();
        services.AddControl(AdminMfaControl);
        services.AddSingleton<IAuthorizationHandler, AdminRequirementHandler>();
        return services;
    }

    /// <summary>
    /// Maps the admin endpoints, answering only to requests received on the admin port (never matched by the Host
    /// header, so on the data-plane port they are 404).
    /// </summary>
    /// <param name="app">Application.</param>
    /// <param name="port">Admin port.</param>
    /// <returns>The application.</returns>
    public static IEndpointRouteBuilder MapLlmAdmin(this IEndpointRouteBuilder app, int port)
    {
        var group = app.MapGroup("/admin/v1").RequireAdminPort(port).RequireAuthorization(Policy).WithTags("Admin");
        group.MapGet("/controls", (IControls controls) => TypedResults.Ok(controls.Report()));
        group.MapGet("/bindings", (BindingCatalogSource bindings) => TypedResults.Ok(bindings.Current.All.Select(b => new
        {
            b.Model,
            b.Version,
            b.Adapter,
            b.Region,
            Endpoint = new Uri(b.Endpoint).GetLeftPart(UriPartial.Authority),
            b.UpstreamModel,
            Priced = b.Pricing?.Currency,
        })));
        return app;
    }

    /// <summary>
    /// The admin role and, under admin-mfa, an MFA authentication method.
    /// </summary>
    public sealed class AdminRequirement : IAuthorizationRequirement;

    /// <summary>
    /// Evaluates <see cref="AdminRequirement"/>.
    /// </summary>
    /// <param name="options">Admin settings.</param>
    /// <param name="controls">The gateway's controls.</param>
    public sealed class AdminRequirementHandler(IOptionsMonitor<LlmAdminOptions> options, IControls controls) : AuthorizationHandler<AdminRequirement>
    {
        /// <inheritdoc />
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminRequirement requirement)
        {
            var settings = options.CurrentValue;
            var hasRole = context.User.FindAll("roles").Any(c => c.Value == settings.RequiredRole);
            var mfa = controls.ModeFor(AdminMfa) == ControlMode.Off || AuthenticationMethods.ProveMfa(context.User, settings.MfaMethods);
            if (hasRole && mfa) context.Succeed(requirement);
            return Task.CompletedTask;
        }
    }
}
