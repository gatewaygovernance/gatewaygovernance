using Platform.Controls;
using Platform.Controls.Model;
using Registry.Domain.Common;

namespace Registry.Api.Controls;

/// <summary>
/// Applies class-limits, the class-crossing guard, per agent: <c>enforce</c> refuses, <c>audit</c> accepts and records the
/// would-be refusal, <c>off</c> accepts silently.
/// </summary>
/// <param name="controls">The registry's controls.</param>
/// <param name="logger">Logger.</param>
/// <param name="http">Current request, for the audit-mode response header.</param>
public sealed class ClassCrossingControl(IControls controls, ILogger<ClassCrossingControl> logger, IHttpContextAccessor http)
{
    /// <summary>
    /// Applies the control to violations found for an agent.
    /// </summary>
    /// <param name="externalKey">Agent external key.</param>
    /// <param name="violations">Class-crossing violations.</param>
    /// <exception cref="DomainRuleException">When enforced and there are violations.</exception>
    public void Apply(string externalKey, IReadOnlyList<GuardViolation> violations)
    {
        if (violations.Count == 0) return;
        var mode = controls.ModeFor(RegistryControls.ClassCrossing, ControlTarget.Agent(externalKey));
        if (mode == ControlMode.Enforce) DomainRuleException.ThrowIfAny(violations);
        if (mode != ControlMode.Audit) return;

        logger.LogWarning("Audit: enterprise agent {ExternalKey} crosses its class (class-limits in audit mode): {Violations}.", externalKey, string.Join("; ", violations.Select(v => v.Code)));
        RegistryControlAudit.Record(http.HttpContext, RegistryControls.ClassCrossing, "class_crossing");
    }
}
