using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;

namespace Registry.Api.Security;

/// <summary>
/// Configures JWT bearer authentication against the configured issuer and the registry's role-based policies.
/// </summary>
public static class SecurityServiceCollectionExtensions
{
    /// <summary>Configuration section holding <c>Authority</c>, <c>Audience</c> and <c>RequireHttpsMetadata</c>.</summary>
    public const string SectionName = "Authentication";

    /// <summary>
    /// Adds authentication and authorization. Claims are not remapped so <c>roles</c>, <c>sub</c>, <c>oid</c> and
    /// <c>amr</c> keep their token names regardless of issuer (Entra or Keycloak). Changes, approvals and administrative
    /// reads additionally require MFA (<see cref="MfaRequirement"/>).
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddRegistrySecurity(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.Authority = section["Authority"];
                options.Audience = section["Audience"];
                options.RequireHttpsMetadata = section.GetValue("RequireHttpsMetadata", true);
                options.MapInboundClaims = false;
                options.TokenValidationParameters.NameClaimType = "preferred_username";
                options.TokenValidationParameters.RoleClaimType = "roles";
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(RegistryPolicies.Read, p => p.RequireRole(
                RegistryRoles.Reader, RegistryRoles.Editor, RegistryRoles.Approver, RegistryRoles.Admin, RegistryRoles.ComplianceReviewer, RegistryRoles.SecurityReviewer,
                RegistryRoles.IdentityAdmin, RegistryRoles.SponsorAssigner, RegistryRoles.DetectionOwner, RegistryRoles.Pipeline))
            .AddPolicy(RegistryPolicies.Write, p => p.RequireRole(RegistryRoles.Editor, RegistryRoles.Admin).AddRequirements(new MfaRequirement()))
            .AddPolicy(RegistryPolicies.Approve, p => p.RequireRole(RegistryRoles.Approver).AddRequirements(new MfaRequirement()))
            .AddPolicy(RegistryPolicies.Administer, p => p.RequireRole(RegistryRoles.Admin).AddRequirements(new MfaRequirement()))
            .AddPolicy(RegistryPolicies.Review, p => p.RequireRole(RegistryRoles.ComplianceReviewer).AddRequirements(new MfaRequirement()))
            .AddPolicy(RegistryPolicies.Gateway, p => p.RequireRole(RegistryRoles.Gateway))
            .AddPolicy(RegistryPolicies.AgentSelf, p => p.RequireRole(RegistryRoles.Agent))
            .AddPolicy(RegistryPolicies.SecurityReview, p => p.RequireRole(RegistryRoles.SecurityReviewer).AddRequirements(new MfaRequirement()))
            .AddPolicy(RegistryPolicies.IdentityAdmin, p => p.RequireRole(RegistryRoles.IdentityAdmin).AddRequirements(new MfaRequirement()))
            .AddPolicy(RegistryPolicies.SponsorAssign, p => p.RequireRole(RegistryRoles.SponsorAssigner).AddRequirements(new MfaRequirement()))
            .AddPolicy(RegistryPolicies.PeopleSync, p => p.RequireRole(RegistryRoles.Pipeline, RegistryRoles.IdentityAdmin).AddRequirements(new MfaRequirement()))
            .AddPolicy(RegistryPolicies.PeopleWrite, p => p.RequireRole(RegistryRoles.Editor, RegistryRoles.Admin, RegistryRoles.Pipeline, RegistryRoles.IdentityAdmin).AddRequirements(new MfaRequirement()))
            .AddPolicy(RegistryPolicies.DirectoryEvents, p => p.RequireRole(RegistryRoles.DirectoryWebhook, RegistryRoles.Pipeline).AddRequirements(new MfaRequirement()))
            .AddPolicy(RegistryPolicies.AuditRead, p => p.RequireRole(RegistryRoles.Admin, RegistryRoles.ComplianceReviewer).AddRequirements(new MfaRequirement()))
            .AddPolicy(RegistryPolicies.ConfigWrite, p => p.AddRequirements(new ConfigWriteRequirement(), new MfaRequirement()));
        services.AddSingleton<IAuthorizationHandler, ConfigWriteHandler>();
        services.AddSingleton<IAuthorizationHandler, MfaRequirementHandler>();

        return services;
    }
}
