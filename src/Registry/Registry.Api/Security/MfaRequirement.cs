using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Security.Authentication;
using Registry.Api.Controls;
using Registry.Api.Hosting;

namespace Registry.Api.Security;

/// <summary>
/// Requirement on every registry change, approval and administrative read (admin-mfa, registry-audit-retention): a person must have
/// authenticated with MFA. Separation of duties (SP-06) is only as strong as the authentication of the people who hold
/// the separated roles.
/// </summary>
public sealed class MfaRequirement : IAuthorizationRequirement;

/// <summary>
/// Evaluates <see cref="MfaRequirement"/>: succeeds for a person whose token proves MFA, and for service principals
/// (the GitOps pipeline and gateways), which hold only service roles and authenticate with workload identity. The check
/// follows the admin-mfa mode: <c>audit</c> lets a person without MFA through with a warning, <c>off</c> skips it.
/// </summary>
/// <param name="options">Registry options (accepted MFA methods).</param>
/// <param name="controls">The registry's controls.</param>
/// <param name="logger">Logger.</param>
public sealed class MfaRequirementHandler(IOptionsMonitor<RegistryOptions> options, IControls controls, ILogger<MfaRequirementHandler> logger)
    : AuthorizationHandler<MfaRequirement>
{
    /// <inheritdoc />
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, MfaRequirement requirement)
    {
        var user = context.User;
        var mode = controls.ModeFor(RegistryControls.ChangeMfa);
        if (mode == ControlMode.Off || RegistryRoles.IsServiceOnly(user) || AuthenticationMethods.ProveMfa(user, options.CurrentValue.EffectiveMfaMethods))
        {
            context.Succeed(requirement);
        }
        else if (mode == ControlMode.Audit)
        {
            logger.LogWarning("Audit: {Actor} has no MFA authentication method (admin-mfa in audit mode).", user.ActorId());
            RegistryControlAudit.Record(context.Resource as HttpContext, RegistryControls.ChangeMfa, "mfa_required");
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
