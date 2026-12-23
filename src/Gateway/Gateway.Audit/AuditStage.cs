using System.Diagnostics;
using Gateway.Core;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Platform.Audit;
using Platform.Policy.Client;

namespace Gateway.Audit;

/// <summary>
/// The outermost stage (call-audit, plan item 4.8): every request produces exactly one audit event with its final decision,
/// including refusals by any later stage and requests the agent abandons (<c>client_aborted</c>, recorded with the
/// capability already resolved, so closing the connection mid-call never avoids the record). Audit is a control: when
/// the audit sink's backlog is over its threshold (the audit pipeline is down), requests are refused with
/// <c>audit_unavailable</c> before any work is done. Security-relevant events also go to the SIEM sink (MG-I02).
/// </summary>
/// <param name="audit">Fail-closed audit sink.</param>
/// <param name="siem">Best-effort SIEM sink.</param>
/// <param name="events">Event factory.</param>
/// <param name="telemetry">Call span attributes and per-agent metrics (ADR-0014).</param>
/// <param name="logger">Logger.</param>
public sealed class AuditStage(
    [FromKeyedServices(GatewayAuditServiceCollectionExtensions.AuditSection)] EventSink audit,
    [FromKeyedServices(GatewayAuditServiceCollectionExtensions.SiemSection)] EventSink siem,
    GatewayAuditEventFactory events,
    CallTelemetry telemetry,
    ILogger<AuditStage> logger) : IGatewayStage
{
    /// <inheritdoc />
    public int Order => StageOrder.Audit;

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> InvokeAsync(GatewayContext context, GatewayDelegate next)
    {
        if (!audit.IsAccepting)
        {
            logger.LogCritical("Audit backlog {Backlog} is over its threshold; refusing requests (trace {TraceId}).", audit.Backlog, context.TraceId);
            throw GatewayRejection.Unavailable(GatewayReasons.AuditUnavailable, "Auditing is temporarily unavailable.");
        }

        var started = Stopwatch.GetTimestamp();
        try
        {
            var response = await next(context);
            var (decision, reason) = Classify(response);
            if (decision == AuditDecisions.Allow && ShadowMode.Violations(context) is { Count: > 0 } wouldDeny)
            {
                reason = ShadowMode.ReasonPrefix + string.Join(',', wouldDeny.Distinct());
            }
            else if (decision == AuditDecisions.Allow && context.Items.ContainsKey(GatewayReasons.InputRequired))
            {
                reason = GatewayReasons.InputRequired;
            }

            if (decision == AuditDecisions.Allow && ControlAudit.Findings(context) is { Count: > 0 } audited)
            {
                var findings = string.Join(',', audited.Select(f => ControlAudit.ReasonPrefix + f));
                reason = reason is null ? findings : $"{reason};{findings}";
            }

            Record(context, decision, reason, started);
            return response;
        }
        catch (GatewayRejection rejection)
        {
            Record(context, DecisionFor(rejection), rejection.Reason, started);
            throw;
        }
        catch (PolicyUnavailableException)
        {
            Record(context, AuditDecisions.Error, GatewayReasons.PolicyUnavailable, started);
            throw;
        }
        catch (Exception)
        {
            Record(context, AuditDecisions.Error, context.Http.RequestAborted.IsCancellationRequested ? GatewayReasons.ClientAborted : "internal_error", started);
            throw;
        }
    }

    /// <summary>
    /// Writes the event to the audit sink and, when security-relevant, to the SIEM sink.
    /// </summary>
    private void Record(GatewayContext context, string decision, string? reason, long started)
    {
        var elapsed = Stopwatch.GetElapsedTime(started);
        var auditEvent = events.Create(context, decision, reason, elapsed);
        audit.TryRecord(auditEvent);
        var method = new KeyValuePair<string, object?>("method", auditEvent.Method);
        var outcome = new KeyValuePair<string, object?>("decision", decision);
        GatewayTelemetry.RequestDuration.Record(elapsed.TotalMilliseconds, method, outcome);
        GatewayTelemetry.Decisions.Add(1, method, outcome, new("reason", auditEvent.Reason ?? "none"), new("agent", context.Policy?.ExternalKey ?? "unknown"));
        if (auditEvent.IsSecurityRelevant) siem.TryRecord(auditEvent);
        if (GatewayAuditEventFactory.GuardrailDecision(auditEvent) is { } guardrail)
        {
            audit.TryRecord(guardrail);
            siem.TryRecord(guardrail);
        }
        telemetry.Record(Activity.Current, context, auditEvent);
    }

    /// <summary>
    /// Classifies a completed response: success is allow; a structured refusal (e.g. unknown tool) is deny; any other
    /// error (e.g. a backend failure) is error.
    /// </summary>
    private static (string Decision, string? Reason) Classify(JsonRpcResponse? response) =>
        response?.Error is not { } error
            ? (AuditDecisions.Allow, null)
            : error.Data?["reason"]?.ToString() is { } reason
                ? (AuditDecisions.Deny, reason)
                : (AuditDecisions.Error, "backend_error");

    /// <summary>
    /// Maps a rejection to a decision.
    /// </summary>
    private static string DecisionFor(GatewayRejection rejection) => rejection switch
    {
        { Reason: GatewayReasons.RateLimited } => AuditDecisions.Throttle,
        { HttpStatus: >= 500 } => AuditDecisions.Error,
        _ => AuditDecisions.Deny,
    };
}
