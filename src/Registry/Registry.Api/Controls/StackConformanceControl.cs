using Platform.Controls;
using Platform.Controls.Model;
using Registry.Domain.Agents;
using Registry.Domain.Catalog;
using Registry.Domain.Common;
using Registry.Infrastructure.Catalog;

namespace Registry.Api.Controls;

/// <summary>
/// Applies the approved-stack policy (approved-server-stack) and manifest signing (manifest-signature) to a server (ADR-0013 decisions 2 and 3).
/// A protocol the gateways cannot negotiate is always refused. A non-conforming stack is refused while approved-server-stack is
/// enforced for the server, and an unsigned or unverified manifest while manifest-signature is. Audit mode records the would-be
/// refusal. The same rules gate activation and decide whether the effective policy routes the server.
/// </summary>
/// <param name="source">The approved-stack policy, if configured.</param>
/// <param name="controls">The registry's controls.</param>
/// <param name="logger">Logger.</param>
/// <param name="http">Current request, for the audit-mode response header.</param>
public sealed class StackConformanceControl(ApprovedStackSource source, IControls controls, ILogger<StackConformanceControl> logger, IHttpContextAccessor http)
{
    /// <summary>Whether an approved-stack policy is configured.</summary>
    public bool HasPolicy => source.Policy is not null;

    /// <summary>
    /// Evaluates a server's stack.
    /// </summary>
    /// <param name="server">Server.</param>
    /// <param name="now">Evaluation time.</param>
    /// <returns>The conformance.</returns>
    public StackConformance Evaluate(McpServer server, DateTimeOffset now) =>
        source.Policy?.Evaluate(server.Stack, server.CreatedAt, now) ?? StackConformance.Unevaluated;

    /// <summary>
    /// Returns why the server may not be activated or routed.
    /// </summary>
    /// <param name="server">Server.</param>
    /// <param name="now">Evaluation time.</param>
    /// <param name="recordAudit">Whether to record audit-mode findings on the current request.</param>
    /// <returns>Violations; empty when admitted.</returns>
    public IReadOnlyList<GuardViolation> Violations(McpServer server, DateTimeOffset now, bool recordAudit = false)
    {
        var violations = new List<GuardViolation>();
        var conformance = Evaluate(server, now);
        if (conformance.Result == StackResult.ProtocolRefused)
        {
            violations.Add(new GuardViolation("catalog.protocol_refused", string.Join(" ", conformance.Reasons)));
        }
        else if (!conformance.Admitted && Applies(RegistryControls.ApprovedStack, server, recordAudit, "stack_nonconforming"))
        {
            violations.Add(new GuardViolation("catalog.stack_nonconforming", string.Join(" ", conformance.Reasons)));
        }

        if (server.SignatureKeyId is null && Applies(RegistryControls.ManifestSignature, server, recordAudit, "manifest_unsigned"))
        {
            violations.Add(new GuardViolation("catalog.manifest_unsigned", "The server's manifest is not signed by a trusted key."));
        }

        return violations;
    }

    /// <summary>
    /// Evaluates an agent's runtime against the agent SDKs (AR-F01, ADR-0016 decision 8).
    /// </summary>
    /// <param name="agent">Agent.</param>
    /// <param name="now">Evaluation time.</param>
    /// <returns>The conformance.</returns>
    public StackConformance EvaluateAgent(Agent agent, DateTimeOffset now) =>
        source.Policy?.EvaluateAgent(agent.Runtime, agent.CreatedAt, now) ?? StackConformance.Unevaluated;

    /// <summary>
    /// Returns why an agent may not be activated: a protocol the gateways cannot negotiate always, a non-conforming
    /// runtime while approved-agent-stack is enforced for the agent.
    /// </summary>
    /// <param name="agent">Agent.</param>
    /// <param name="now">Evaluation time.</param>
    /// <returns>Violations; empty when admitted.</returns>
    public IReadOnlyList<GuardViolation> AgentViolations(Agent agent, DateTimeOffset now)
    {
        var conformance = EvaluateAgent(agent, now);
        if (conformance.Result == StackResult.ProtocolRefused) return [new GuardViolation("agent.protocol_refused", string.Join(" ", conformance.Reasons))];
        return !conformance.Admitted && Applies(RegistryControls.AgentRuntime, ControlTarget.Agent(agent.ExternalKey), agent.ExternalKey, true, "runtime_nonconforming")
            ? [new GuardViolation("agent.runtime_nonconforming", string.Join(" ", conformance.Reasons))]
            : [];
    }

    /// <summary>
    /// Returns whether a control refuses for the server, recording audit-mode findings when asked.
    /// </summary>
    private bool Applies(string control, McpServer server, bool recordAudit, string reason) =>
        Applies(control, ControlTarget.Server(server.Key), server.Key, recordAudit, reason);

    /// <summary>
    /// Returns whether a control refuses for a target, recording audit-mode findings when asked.
    /// </summary>
    private bool Applies(string control, ControlTarget target, string name, bool recordAudit, string reason)
    {
        var mode = controls.ModeFor(control, target);
        if (mode == ControlMode.Audit && recordAudit)
        {
            logger.LogWarning("Audit: {Target} would be refused by {Control} ({Reason}).", name, control, reason);
            RegistryControlAudit.Record(http.HttpContext, control, reason);
        }

        return mode == ControlMode.Enforce;
    }
}
