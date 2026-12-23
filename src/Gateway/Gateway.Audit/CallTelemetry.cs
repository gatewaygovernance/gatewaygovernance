using System.Diagnostics;
using Gateway.Core;
using Gateway.Core.Errors;
using Gateway.Core.Pipeline;
using Gateway.Core.Policy;
using Platform.Audit;
using Platform.Observability;
using Platform.Policy;

namespace Gateway.Audit;

/// <summary>
/// Writes a call's attributes onto its span (OTel MCP and GenAI conventions plus <c>mcp_gateway.*</c>, ADR-0014
/// decision 1), keeps denied and failed calls sampled (decision 3), and records the per-agent metrics (decision 5).
/// </summary>
/// <param name="pseudonymizer">Subject pseudonymizer.</param>
public sealed class CallTelemetry(SubjectPseudonymizer pseudonymizer)
{
    /// <summary>Methods that read or act on data; their spans are always sampled.</summary>
    private static readonly HashSet<string?> DataAccessMethods = new(StringComparer.Ordinal) { "tools/call", "prompts/get", "resources/read" };

    /// <summary>
    /// Records the call.
    /// </summary>
    /// <param name="activity">The call span (the audit stage's span), if any.</param>
    /// <param name="context">Request context.</param>
    /// <param name="auditEvent">The call's audit event.</param>
    public void Record(Activity? activity, GatewayContext context, AuditEvent auditEvent)
    {
        var allowed = auditEvent.Decision == AuditDecisions.Allow;
        var outcome = GatewayReasonClasses.OutcomeOf(allowed, auditEvent.Reason);
        var upstream = context.Items.TryGetValue(GatewayTelemetry.UpstreamElapsedItem, out var value) && value is double ms ? ms : 0d;
        var agent = new KeyValuePair<string, object?>("agent", auditEvent.AgentId?.ToString() ?? "unknown");

        if (auditEvent.Method == "tools/call")
        {
            GatewayTelemetry.ToolCalls.Add(1, agent, new("server", auditEvent.ServerKey ?? "unknown"), new("tool", auditEvent.Tool ?? "unknown"), new("outcome", outcome));
        }

        if (auditEvent.Reason == GatewayReasons.InspectionBlocked)
        {
            GatewayTelemetry.GuardrailBlocks.Add(1, agent, new("server", auditEvent.ServerKey ?? "unknown"));
        }

        if (activity is null) return;
        activity.DisplayName = auditEvent.Tool is { } target ? $"{auditEvent.Method} {target}" : auditEvent.Method ?? activity.DisplayName;
        activity.SetTag("mcp.method.name", auditEvent.Method);
        activity.SetTag("mcp.session.id", context.Session?.IdHash);
        activity.SetTag("mcp.protocol.version", context.ProtocolVersion);
        activity.SetTag("jsonrpc.request.id", context.Request.Id?.ToJsonString());
        if (auditEvent.Method == "tools/call")
        {
            activity.SetTag("gen_ai.operation.name", "execute_tool");
            activity.SetTag("gen_ai.tool.name", auditEvent.Tool);
        }

        activity.SetTag("mcp_gateway.agent.id", auditEvent.AgentId?.ToString());
        activity.SetTag("mcp_gateway.agent.environment", auditEvent.Environment);
        activity.SetTag("mcp_gateway.persona", auditEvent.Persona);
        activity.SetTag("mcp_gateway.subject.pseudonym", pseudonymizer.Pseudonym(auditEvent.SubjectProvider, auditEvent.SubjectId));
        activity.SetTag("mcp_gateway.server.key", auditEvent.ServerKey);
        activity.SetTag("mcp_gateway.server.version", auditEvent.ServerVersion);
        activity.SetTag("mcp_gateway.tool.schema_hash", ResolvedCapability.Of(context)?.Entry.ManifestHash);
        activity.SetTag("mcp_gateway.data_classes", auditEvent.DataClasses.Count > 0 ? string.Join(',', auditEvent.DataClasses) : null);
        activity.SetTag("mcp_gateway.decision", auditEvent.Decision);
        activity.SetTag("mcp_gateway.reason", auditEvent.Reason);
        activity.SetTag("mcp_gateway.outcome.class", outcome);
        activity.SetTag("mcp_gateway.inspection.outcome", auditEvent.InspectionOutcome);
        activity.SetTag("mcp_gateway.duration.upstream_ms", Math.Round(upstream, 3));
        activity.SetTag("mcp_gateway.duration.gateway_ms", Math.Round(Math.Max(0, (auditEvent.DurationMs ?? 0) - upstream), 3));
        if (!allowed)
        {
            activity.SetTag("error.type", auditEvent.Reason ?? outcome);
            activity.SetStatus(ActivityStatusCode.Error);
        }

        if (MustKeep(context, auditEvent)) KeepSampled(activity);
    }

    /// <summary>
    /// Whether a call is kept whatever the sample ratio (OB-O02): a denied or failed call, data access, or any call for
    /// an external persona.
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <param name="auditEvent">The call's audit event.</param>
    /// <returns><c>true</c> when the span must be exported.</returns>
    public static bool MustKeep(GatewayContext context, AuditEvent auditEvent) =>
        auditEvent.Decision != AuditDecisions.Allow
        || DataAccessMethods.Contains(auditEvent.Method)
        || (context.Subject?.Persona is { } persona && context.Policy?.Personas?.FirstOrDefault(p => p.Id == persona)?.Audience == PolicyPersonaDto.External);

    /// <summary>
    /// Marks the span and its in-process ancestors as sampled, so a denial is exported whatever the sample ratio.
    /// </summary>
    private static void KeepSampled(Activity activity)
    {
        for (var current = activity; current is not null; current = current.Parent)
        {
            current.ActivityTraceFlags |= ActivityTraceFlags.Recorded;
        }
    }
}
