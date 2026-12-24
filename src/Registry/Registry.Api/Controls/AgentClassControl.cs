using Platform.Controls;
using Platform.Controls.Model;
using Registry.Domain.Agents;

namespace Registry.Api.Controls;

/// <summary>
/// Applies the agent-class mode to an agent registration or update: <c>enforce</c> refuses a declared class that contradicts
/// the creation path, <c>audit</c> keeps it and logs a warning, <c>off</c> keeps it silently.
/// </summary>
/// <param name="controls">The registry's controls.</param>
/// <param name="logger">Logger.</param>
/// <param name="http">Current request, for the audit-mode response header.</param>
public sealed class AgentClassControl(IControls controls, ILogger<AgentClassControl> logger, IHttpContextAccessor http)
{
    /// <summary>
    /// Returns whether the class rule is enforced for an agent, logging a would-be refusal in audit mode.
    /// </summary>
    /// <param name="externalKey">Agent external key.</param>
    /// <param name="definition">Requested definition.</param>
    /// <returns><c>true</c> when a contradicting class must be refused.</returns>
    public bool Enforces(string externalKey, AgentDefinition definition)
    {
        var mode = controls.ModeFor(RegistryControls.AgentClassByCreationPath, ControlTarget.Agent(externalKey));
        if (mode == ControlMode.Audit && AgentClassRules.Contradicts(definition.Class, definition.CreatedVia))
        {
            logger.LogWarning(
                "Audit: agent {ExternalKey} declares class {Declared}, which contradicts creation path {CreatedVia} (agent-class in audit mode).",
                externalKey, definition.Class, definition.CreatedVia);
            RegistryControlAudit.Record(http.HttpContext, RegistryControls.AgentClassByCreationPath, "class_mismatch");
        }

        return mode == ControlMode.Enforce;
    }
}
