using LlmGateway.Pipeline.Controls;
using Microsoft.Extensions.Options;
using Platform.Audit;

namespace LlmGateway.Pipeline.Audit;

/// <summary>
/// Builds the content-free <c>llm.request</c> event (ADR-0017 decision 9) and, when inspection found something, its
/// <c>guardrail.decision</c> companion.
/// </summary>
/// <param name="options">Gateway options.</param>
/// <param name="clock">Clock.</param>
public sealed class LlmAuditEvents(IOptions<LlmGatewayOptions> options, TimeProvider clock)
{
    /// <summary>
    /// Builds the call's event.
    /// </summary>
    /// <param name="context">Call context.</param>
    /// <param name="decision">Final decision.</param>
    /// <param name="reason">Reason, including <c>audit:</c> findings.</param>
    /// <param name="elapsed">Gateway processing time.</param>
    /// <returns>The event.</returns>
    public AuditEvent Create(LlmContext context, string decision, string? reason, TimeSpan elapsed)
    {
        var caller = context.Caller;
        var policy = context.Policy;
        var route = context.Route;
        return new AuditEvent
        {
            Timestamp = clock.GetUtcNow(),
            Source = LlmControls.Component,
            EventType = AuditEventTypes.LlmRequest,
            Decision = decision,
            Reason = reason,
            TraceId = context.TraceId,
            Environment = options.Value.Environment,
            AgentId = policy?.AgentId ?? caller?.KeyAgentId,
            AgentPrincipal = caller?.Principal,
            AgentProvider = caller?.Provider,
            SubjectId = caller?.Subject?.Subject,
            SubjectProvider = caller?.Subject?.ProviderId,
            Persona = caller?.Persona,
            Method = context.Operation,
            Operation = context.Operation,
            CredentialKind = caller?.CredentialKind,
            CredentialId = caller?.CredentialId ?? context.PresentedCredential,
            Model = route?.ModelKey,
            ModelVersion = route?.Version,
            DataClasses = route?.Allowed?.DataClasses ?? [],
            ProviderBinding = context.ServedBy?.Name,
            UpstreamModel = context.Completion?.UpstreamModel ?? context.Embeddings?.UpstreamModel ?? context.ServedBy?.UpstreamModel,
            Stream = context.Chat?.Stream,
            FinishReason = context.Completion?.Choices.FirstOrDefault()?.FinishReason,
            InputTokens = context.Usage?.InputTokens,
            OutputTokens = context.Usage?.OutputTokens,
            CachedInputTokens = context.Usage?.CachedInputTokens,
            Cost = context.Cost,
            Currency = context.Cost is null ? null : context.ServedBy?.Pricing?.Currency,
            BudgetUtilization = context.BudgetUtilization,
            InspectionOutcome = context.InspectionOutcome,
            InspectionViolations = new Dictionary<string, int>(context.InspectionViolations),
            RedactedSpans = context.RedactedSpans,
            ComplianceProfiles = policy?.Compliance?.ProfileIds ?? [],
            DurationMs = elapsed.TotalMilliseconds,
            UpstreamMs = context.UpstreamMs,
            TimeToFirstTokenMs = context.TimeToFirstTokenMs,
            RequestId = context.Operation == Model.LlmOperations.Chat ? context.RequestId : null,
            FailedOver = context.ServedBy is null ? null : context.FailedOver,
            PromptVersion = context.PromptVersion,
        };
    }

    /// <summary>
    /// Builds the <c>guardrail.decision</c> event for a call whose inspection found something.
    /// </summary>
    /// <param name="call">The call's event.</param>
    /// <returns>The event, or <c>null</c> when nothing was found.</returns>
    public static AuditEvent? GuardrailDecision(AuditEvent call) =>
        call.InspectionViolations.Count == 0
            ? null
            : call with
            {
                EventId = Guid.NewGuid(),
                EventType = AuditEventTypes.GuardrailDecision,
            };
}
