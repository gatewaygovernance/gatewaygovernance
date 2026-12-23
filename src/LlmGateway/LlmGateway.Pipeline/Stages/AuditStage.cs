using System.Diagnostics;
using LlmGateway.Pipeline.Audit;
using LlmGateway.Pipeline.Errors;
using LlmGateway.Pipeline.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Platform.Audit;

namespace LlmGateway.Pipeline.Stages;

/// <summary>
/// The outermost stage: every call produces exactly one <c>llm.request</c> event with its final decision, including
/// refusals by any later stage. Audit is a control: while the audit sink is not accepting, calls are refused with
/// <c>audit_unavailable</c> before any work is done. Security-relevant events also go to the SIEM sink.
/// </summary>
/// <param name="audit">Fail-closed audit sink.</param>
/// <param name="siem">Best-effort SIEM sink.</param>
/// <param name="events">Event factory.</param>
/// <param name="telemetry">Span attributes and metrics.</param>
/// <param name="capture">Optional content capture on the span.</param>
/// <param name="logger">Logger.</param>
public sealed class AuditStage(
    [FromKeyedServices(LlmAuditSections.Audit)] EventSink audit,
    [FromKeyedServices(LlmAuditSections.Siem)] EventSink siem,
    LlmAuditEvents events,
    LlmCallTelemetry telemetry,
    ContentCapture capture,
    ILogger<AuditStage> logger) : ILlmStage
{
    /// <inheritdoc />
    public int Order => StageOrder.Audit;

    /// <inheritdoc />
    public async Task InvokeAsync(LlmContext context, LlmDelegate next)
    {
        if (!audit.IsAccepting)
        {
            logger.LogCritical("Audit backlog {Backlog} is over its threshold; refusing calls (trace {TraceId}).", audit.Backlog, context.TraceId);
            throw LlmRejection.Unavailable(LlmReasons.AuditUnavailable, "Auditing is temporarily unavailable.");
        }

        using var activity = LlmTelemetry.Source.StartActivity(context.Operation, ActivityKind.Internal);
        var started = Stopwatch.GetTimestamp();
        try
        {
            await next(context);
            await capture.CaptureAsync(activity, context);
            var findings = context.AuditFindings.Count == 0 ? null : string.Join(',', context.AuditFindings.Select(f => ControlAuditPrefix + f));
            Record(activity, context, AuditDecisions.Allow, findings, started);
        }
        catch (LlmRejection rejection)
        {
            Record(activity, context, DecisionFor(rejection), rejection.Reason, started);
            throw;
        }
        catch (OperationCanceledException) when (context.Http.RequestAborted.IsCancellationRequested)
        {
            Record(activity, context, AuditDecisions.Error, LlmReasons.ClientAborted, started);
            throw;
        }
        catch (Exception)
        {
            Record(activity, context, AuditDecisions.Error, LlmReasons.InternalError, started);
            throw;
        }
    }

    /// <summary>Prefix of control audit findings in the reason (ADR-0011 decision 2).</summary>
    public const string ControlAuditPrefix = "audit:";

    /// <summary>
    /// Writes the event to the audit sink and, when security-relevant, to the SIEM sink, then records telemetry.
    /// </summary>
    private void Record(Activity? activity, LlmContext context, string decision, string? reason, long started)
    {
        var elapsed = Stopwatch.GetElapsedTime(started);
        var auditEvent = events.Create(context, decision, reason, elapsed);
        audit.TryRecord(auditEvent);
        if (auditEvent.IsSecurityRelevant) siem.TryRecord(auditEvent);
        if (LlmAuditEvents.GuardrailDecision(auditEvent) is { } guardrail)
        {
            audit.TryRecord(guardrail);
            siem.TryRecord(guardrail);
        }

        telemetry.Record(activity, context, auditEvent, elapsed);
    }

    /// <summary>
    /// Maps a rejection to a decision: ceilings throttle, dependency failures are errors, the rest are denials.
    /// </summary>
    private static string DecisionFor(LlmRejection rejection) => rejection.Status switch
    {
        429 => AuditDecisions.Throttle,
        >= 500 => AuditDecisions.Error,
        _ => AuditDecisions.Deny,
    };
}

/// <summary>
/// Event sink sections and service keys.
/// </summary>
public static class LlmAuditSections
{
    /// <summary>Fail-closed audit sink.</summary>
    public const string Audit = "Audit";

    /// <summary>Best-effort SIEM sink.</summary>
    public const string Siem = "Siem";
}
