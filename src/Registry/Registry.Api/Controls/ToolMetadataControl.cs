using Platform.Controls;
using Platform.Controls.Model;
using Registry.Contracts.Catalog;
using Registry.Domain.Common;

namespace Registry.Api.Controls;

/// <summary>
/// Applies tool-metadata to a server registration (ADR-0013 decision 1): every tool declares <c>writes</c>, a
/// <c>requiredScope</c> and an explicit <c>dataClasses</c> list. <c>enforce</c> refuses the registration, <c>audit</c>
/// accepts it with a warning, <c>off</c> accepts it silently. Overridable per server.
/// </summary>
/// <param name="controls">The registry's controls.</param>
/// <param name="logger">Logger.</param>
/// <param name="http">Current request, for the audit-mode response header.</param>
public sealed class ToolMetadataControl(IControls controls, ILogger<ToolMetadataControl> logger, IHttpContextAccessor http)
{
    /// <summary>
    /// Checks the tools of a registration.
    /// </summary>
    /// <param name="serverKey">Catalog key.</param>
    /// <param name="request">Registration.</param>
    /// <exception cref="DomainRuleException">When tool-metadata is enforced and a tool is missing metadata.</exception>
    public void Check(string serverKey, McpServerRequest request)
    {
        var violations = (request.Tools ?? []).SelectMany(Missing).ToList();
        if (violations.Count == 0) return;

        var mode = controls.ModeFor(RegistryControls.ToolMetadataRequired, ControlTarget.Server(serverKey));
        if (mode == ControlMode.Enforce) DomainRuleException.ThrowIfAny(violations);
        if (mode != ControlMode.Audit) return;

        logger.LogWarning("Audit: server {Server} registers tools without required metadata (tool-metadata in audit mode): {Violations}.", serverKey, string.Join("; ", violations.Select(v => v.Message)));
        RegistryControlAudit.Record(http.HttpContext, RegistryControls.ToolMetadataRequired, "tool_metadata_missing");
    }

    /// <summary>
    /// Returns what a tool is missing.
    /// </summary>
    private static IEnumerable<GuardViolation> Missing(ToolDto tool)
    {
        if (tool.Writes is null) yield return new GuardViolation("catalog.tool_writes_undeclared", $"Tool '{tool.Name}' must declare writes: true or false.");
        if (string.IsNullOrWhiteSpace(tool.RequiredScope)) yield return new GuardViolation("catalog.tool_scope_missing", $"Tool '{tool.Name}' must declare a requiredScope.");
        if (tool.DataClasses is null) yield return new GuardViolation("catalog.tool_untagged", $"Tool '{tool.Name}' must list its dataClasses (an empty list when it touches none).");
    }
}
