using System.Security.Claims;
using Gateway.Core.Controls;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Security.Authentication;

namespace Gateway.Admin;

/// <summary>
/// Requirement for admin-plane calls: the configured admin role and, by default, an MFA authentication method.
/// </summary>
public sealed class AdminRequirement : IAuthorizationRequirement;

/// <summary>
/// The admin-mfa MFA check shared by the admin requirements: <c>enforce</c> requires an MFA method, <c>audit</c> lets the
/// caller through with a warning, <c>off</c> skips it.
/// </summary>
/// <param name="options">Admin options (accepted MFA methods).</param>
/// <param name="controls">The gateway's controls.</param>
/// <param name="logger">Logger.</param>
public sealed class AdminMfaCheck(IOptionsMonitor<AdminOptions> options, IControls controls, ILogger<AdminMfaCheck> logger)
{
    /// <summary>
    /// Returns whether the caller satisfies the MFA control.
    /// </summary>
    /// <param name="user">Caller.</param>
    /// <returns><c>true</c> when MFA is proven or not enforced.</returns>
    public bool IsSatisfied(ClaimsPrincipal user)
    {
        var mode = controls.ModeFor(GatewayControls.AdminMfa);
        if (mode == ControlMode.Off || AuthenticationMethods.ProveMfa(user, options.CurrentValue.MfaMethods)) return true;
        if (mode == ControlMode.Enforce) return false;

        logger.LogWarning("Audit: administrator {Subject} has no MFA authentication method (admin-mfa in audit mode).", user.FindFirst("sub")?.Value ?? user.FindFirst("oid")?.Value);
        return true;
    }
}

/// <summary>
/// Evaluates <see cref="AdminRequirement"/> from the current admin options.
/// </summary>
/// <param name="options">Admin options.</param>
/// <param name="mfa">MFA control check.</param>
public sealed class AdminRequirementHandler(IOptionsMonitor<AdminOptions> options, AdminMfaCheck mfa) : AuthorizationHandler<AdminRequirement>
{
    /// <summary>
    /// Succeeds when the caller has the admin role and satisfies the MFA control (an <c>amr</c> claim proving MFA).
    /// </summary>
    /// <param name="context">Authorization context.</param>
    /// <param name="requirement">Requirement.</param>
    /// <returns>A completed task.</returns>
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminRequirement requirement)
    {
        var settings = options.CurrentValue;
        var user = context.User;
        var hasRole = user.FindAll("roles").Any(c => c.Value == settings.RequiredRole);
        if (hasRole && mfa.IsSatisfied(user)) context.Succeed(requirement);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Read access to the admin plane: an MFA administrator, or the reconciliation job's application identity.
/// </summary>
public sealed class AdminReadRequirement : IAuthorizationRequirement;

/// <summary>
/// Grants read access to administrators (role plus MFA, as for changes) and to app-only tokens carrying the
/// reconciler role. App-only means no delegated <c>scp</c> claim: a user can never obtain reconciler access.
/// </summary>
/// <param name="options">Admin options.</param>
/// <param name="mfa">MFA control check.</param>
public sealed class AdminReadRequirementHandler(IOptionsMonitor<AdminOptions> options, AdminMfaCheck mfa) : AuthorizationHandler<AdminReadRequirement>
{
    /// <inheritdoc />
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminReadRequirement requirement)
    {
        var settings = options.CurrentValue;
        var user = context.User;
        var roles = user.FindAll("roles").Select(c => c.Value).ToList();
        var administrator = roles.Contains(settings.RequiredRole) && mfa.IsSatisfied(user);
        var reconciler = roles.Contains(settings.ReconcilerRole) && !user.HasClaim(c => c.Type == "scp");
        if (administrator || reconciler) context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
