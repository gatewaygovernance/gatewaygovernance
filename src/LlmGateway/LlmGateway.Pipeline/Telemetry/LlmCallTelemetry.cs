using System.Diagnostics;
using LlmGateway.Pipeline.Errors;
using Platform.Audit;
using Platform.Observability;

namespace LlmGateway.Pipeline.Telemetry;

/// <summary>
/// Writes a call's attributes onto its span (OTel GenAI conventions plus <c>llm_gateway.*</c>, matching ADR-0014's set)
/// and records the metrics. Every call sends data to a model, so every call is sampled. The subject appears only as
/// the keyed pseudonym the MCP gateway uses, so one person's tool and model calls correlate.
/// </summary>
/// <param name="pseudonymizer">Subject pseudonymizer.</param>
public sealed class LlmCallTelemetry(SubjectPseudonymizer pseudonymizer)
{
    /// <summary>
    /// Records the call.
    /// </summary>
    /// <param name="activity">The call span, if any.</param>
    /// <param name="context">Call context.</param>
    /// <param name="auditEvent">The call's audit event.</param>
    /// <param name="elapsed">Gateway processing time.</param>
    public void Record(Activity? activity, LlmContext context, AuditEvent auditEvent, TimeSpan elapsed)
    {
        var allowed = auditEvent.Decision == AuditDecisions.Allow;
        var outcome = allowed ? LlmReasonClasses.Ok : LlmReasonClasses.ClassOf(auditEvent.Reason);
        var agent = new KeyValuePair<string, object?>("agent", context.Policy?.ExternalKey ?? "unknown");
        var model = new KeyValuePair<string, object?>("model", auditEvent.Model ?? "unknown");

        LlmTelemetry.Requests.Add(1, agent, model, new("outcome", outcome));
        LlmTelemetry.RequestDuration.Record(elapsed.TotalMilliseconds, model, new("outcome", outcome));
        if (auditEvent.InputTokens is { } input) LlmTelemetry.Tokens.Add(input, agent, model, new("type", "input"));
        if (auditEvent.OutputTokens is { } output) LlmTelemetry.Tokens.Add(output, agent, model, new("type", "output"));
        if (auditEvent.CachedInputTokens is > 0 and var cached) LlmTelemetry.Tokens.Add(cached, agent, model, new("type", "cached"));
        if (auditEvent.Cost is { } cost) LlmTelemetry.Cost.Add((double)cost, agent, model, new("currency", auditEvent.Currency));
        if (auditEvent.FailedOver == true) LlmTelemetry.Fallbacks.Add(1, agent, model);

        if (activity is null) return;
        activity.DisplayName = $"{context.Operation} {auditEvent.Model ?? "unknown"}";
        activity.ActivityTraceFlags |= ActivityTraceFlags.Recorded;
        activity.SetTag("gen_ai.operation.name", context.Operation);
        activity.SetTag("gen_ai.provider.name", context.ServedBy?.Adapter);
        activity.SetTag("gen_ai.request.model", auditEvent.Model);
        activity.SetTag("gen_ai.response.model", auditEvent.UpstreamModel);
        activity.SetTag("gen_ai.usage.input_tokens", auditEvent.InputTokens);
        activity.SetTag("gen_ai.usage.output_tokens", auditEvent.OutputTokens);
        activity.SetTag("gen_ai.response.finish_reasons", auditEvent.FinishReason is { } finish ? new[] { finish } : null);
        activity.SetTag("llm_gateway.agent.id", auditEvent.AgentId?.ToString());
        activity.SetTag("llm_gateway.agent.environment", auditEvent.Environment);
        activity.SetTag("llm_gateway.persona", auditEvent.Persona);
        activity.SetTag("llm_gateway.subject.pseudonym", pseudonymizer.Pseudonym(auditEvent.SubjectProvider, auditEvent.SubjectId));
        activity.SetTag("llm_gateway.credential.kind", auditEvent.CredentialKind);
        activity.SetTag("llm_gateway.model.version", auditEvent.ModelVersion);
        activity.SetTag("llm_gateway.binding", auditEvent.ProviderBinding);
        activity.SetTag("llm_gateway.decision", auditEvent.Decision);
        activity.SetTag("llm_gateway.reason", auditEvent.Reason);
        activity.SetTag("llm_gateway.outcome.class", outcome);
        activity.SetTag("llm_gateway.inspection.outcome", auditEvent.InspectionOutcome);
        activity.SetTag("llm_gateway.duration.upstream_ms", auditEvent.UpstreamMs);
        activity.SetTag("llm_gateway.duration.ttft_ms", auditEvent.TimeToFirstTokenMs);
        activity.SetTag("gen_ai.usage.cache_read.input_tokens", auditEvent.CachedInputTokens);
        activity.SetTag("llm_gateway.cost", auditEvent.Cost is { } spend ? (double)spend : null);
        activity.SetTag("llm_gateway.cost.currency", auditEvent.Currency);
        activity.SetTag("llm_gateway.fallback", auditEvent.FailedOver);
        activity.SetTag("llm_gateway.prompt.version", auditEvent.PromptVersion);
        if (context.Chat is { } chat)
        {
            activity.SetTag("gen_ai.request.temperature", chat.Sampling.Temperature);
            activity.SetTag("gen_ai.request.top_p", chat.Sampling.TopP);
            activity.SetTag("gen_ai.request.seed", chat.Sampling.Seed);
            activity.SetTag("gen_ai.request.presence_penalty", chat.Sampling.PresencePenalty);
            activity.SetTag("gen_ai.request.frequency_penalty", chat.Sampling.FrequencyPenalty);
            activity.SetTag("gen_ai.request.max_tokens", chat.MaxOutputTokens);
        }

        if (!allowed) activity.SetStatus(ActivityStatusCode.Error, auditEvent.Reason);
    }
}
