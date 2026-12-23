using Microsoft.AspNetCore.Authorization;
using Platform.Controls;
using Platform.Controls.Model;
using Registry.Api.Controls;

namespace Registry.Api.Security;

/// <summary>
/// Authorization requirement for changing configuration-owned entities (MCP server registrations, access contracts).
/// </summary>
public sealed class ConfigWriteRequirement : IAuthorizationRequirement;

/// <summary>
/// Allows only the GitOps pipeline principal to write configuration while pipeline-only-config is enforced (the default: "no console
/// edits"). In audit mode editors and administrators may write too, with a warning and an <c>X-Control-Audit</c>
/// response header; when off, they may write silently.
/// </summary>
/// <param name="controls">The registry's controls (pipeline-only-config mode).</param>
/// <param name="logger">Logger.</param>
public sealed class ConfigWriteHandler(IControls controls, ILogger<ConfigWriteHandler> logger) : AuthorizationHandler<ConfigWriteRequirement>
{
    /// <summary>
    /// Succeeds for the pipeline role, or for editors/admins when pipeline-only mode is disabled.
    /// </summary>
    /// <param name="context">Authorization context.</param>
    /// <param name="requirement">The requirement.</param>
    /// <returns>A completed task.</returns>
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, ConfigWriteRequirement requirement)
    {
        var user = context.User;
        var mode = controls.ModeFor(RegistryControls.PipelineOnlyConfig);
        var person = user.IsInRole(RegistryRoles.Editor) || user.IsInRole(RegistryRoles.Admin);
        if (user.IsInRole(RegistryRoles.Pipeline) || (person && mode == ControlMode.Off))
        {
            context.Succeed(requirement);
        }
        else if (person && mode == ControlMode.Audit)
        {
            logger.LogWarning("Audit: {Actor} changed configuration outside the pipeline (pipeline-only-config in audit mode).", user.ActorId());
            RegistryControlAudit.Record(context.Resource as HttpContext, RegistryControls.PipelineOnlyConfig, "pipeline_required");
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
