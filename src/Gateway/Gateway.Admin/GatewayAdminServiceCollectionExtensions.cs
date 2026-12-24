using System.Text.Json.Serialization;
using Gateway.Core.Controls;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Platform.Configuration.Hosting;
using Platform.Controls.Hosting;
using Platform.Controls.Model;
using Platform.Security.Authentication;

namespace Gateway.Admin;

/// <summary>
/// Registers admin-plane authentication (a dedicated JWT scheme) and authorization.
/// </summary>
public static class GatewayAdminServiceCollectionExtensions
{
    /// <summary>Authentication scheme for administrators.</summary>
    public const string Scheme = "GatewayAdmin";

    /// <summary>
    /// admin-mfa on the admin plane. The deprecated <c>Admin:RequireMfa: false</c> still turns it off, with a warning.
    /// </summary>
    public static ControlDefinition AdminMfaControl { get; } = new(GatewayControls.AdminMfa, "Administrators prove MFA", SupportsAudit: true, [])
    {
        Legacy = configuration =>
        {
            var setting = $"{AdminOptions.SectionName}:{nameof(AdminOptions.RequireMfa)}";
            return configuration.GetValue(setting, true) ? [] : [new LegacyMode(setting, ControlMode.Off)];
        },
    };

    /// <summary>
    /// Adds admin authentication, the admin policy and admin-port routing. Settings are read lazily from <see cref="AdminOptions"/>.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddGatewayAdmin(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<AdminOptions>(configuration.GetSection(AdminOptions.SectionName));
        services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

        AdminSchemes.KeepOffTheDataPlane();
        services.AddAuthentication().AddJwtBearer(Scheme, _ => { });
        services.AddOptions<JwtBearerOptions>(Scheme).Configure<IOptions<AdminOptions>>((jwt, admin) =>
        {
            jwt.Authority = admin.Value.Authority;
            jwt.Audience = admin.Value.Audience;
            jwt.RequireHttpsMetadata = admin.Value.RequireHttpsMetadata;
            jwt.MapInboundClaims = false;
            jwt.TokenValidationParameters.RoleClaimType = "roles";
        });

        services.AddAuthorizationBuilder()
            .AddPolicy(AdminEndpoints.Policy, policy => policy
                .AddAuthenticationSchemes(Scheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new AdminRequirement()))
            .AddPolicy(AdminEndpoints.ReadPolicy, policy => policy
                .AddAuthenticationSchemes(Scheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new AdminReadRequirement()));
        services.AddAdminPortRouting();
        services.AddControl(AdminMfaControl);
        services.AddSingleton<AdminMfaCheck>();
        services.AddSingleton<IAuthorizationHandler, AdminRequirementHandler>();
        services.AddSingleton<IAuthorizationHandler, AdminReadRequirementHandler>();
        return services;
    }
}
