using Gateway.Core;
using Gateway.Core.Forwarding;
using Gateway.Core.Pipeline;
using Gateway.Core.Policy;
using Gateway.Policy.Authorization;
using Gateway.Policy.Enforcement;
using Microsoft.Extensions.Options;
using Platform.Audit;
using Platform.State.Enforcement;

namespace Gateway.Audit;

/// <summary>
/// Builds the audit event for one MCP request from what the pipeline established (identity, policy, capability,
/// enforcement, inspection). Only identifiers and decisions are copied; arguments, results and resource URIs never are:
/// <c>Tool</c> names the tool, prompt or resource (by registered name) and <c>Method</c> tells which kind. Free text a
/// caller or server controls is bounded: the method is normalized (<see cref="AuditMethodName"/>) and the reason cut to
/// <see cref="MaxReasonLength"/>, so one request cannot produce an event the audit pipeline cannot carry.
/// </summary>
/// <param name="options">Gateway options (environment).</param>
/// <param name="clock">Time source.</param>
/// <param name="methods">Method normalization.</param>
public sealed class GatewayAuditEventFactory(IOptions<GatewayOptions> options, TimeProvider clock, AuditMethodName methods)
{
    /// <summary>Source name on gateway events.</summary>
    public const string Source = "mcp-gateway";

    /// <summary>Longest reason recorded (a backend server's refusal reason is passed through).</summary>
    public const int MaxReasonLength = 256;

    /// <summary>
    /// Creates the event.
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <param name="decision">Decision (see <see cref="AuditDecisions"/>).</param>
    /// <param name="reason">Reason for a non-allow decision.</param>
    /// <param name="elapsed">Processing time.</param>
    /// <returns>The event.</returns>
    public AuditEvent Create(GatewayContext context, string decision, string? reason, TimeSpan elapsed)
    {
        var policy = context.Policy;
        var capability = ResolvedCapability.Of(context);
        var inspection = context.Inspection;
        var required = policy?.Compliance?.AuditRequiredFields ?? [];
        var injected = context.Items.TryGetValue(InjectedCredentials.Item, out var secret) ? secret as string : null;

        return new AuditEvent
        {
            Timestamp = clock.GetUtcNow(),
            Source = Source,
            EventType = AuditEventTypes.McpRequest,
            Decision = decision,
            Reason = reason is { Length: > MaxReasonLength } ? reason[..MaxReasonLength] : reason,
            TraceId = context.TraceId,
            Environment = options.Value.Environment,
            AgentId = policy?.AgentId,
            AgentPrincipal = context.Actor?.Subject,
            AgentProvider = context.Actor?.ProviderId,
            SubjectId = context.Subject?.Subject,
            SubjectProvider = context.Subject?.ProviderId,
            Persona = context.Subject?.Persona,
            Method = methods.Of(context.Request.Method),
            Tool = capability?.ExposedName,
            ServerKey = capability?.Server.Key,
            ServerVersion = capability?.Server.Version,
            DataClasses = capability?.Entry.DataClasses ?? [],
            SensitiveCategories = capability?.Entry.SensitiveCategories ?? [],
            ObservedDataClasses = inspection?.ObservedDataClasses ?? [],
            InspectionOutcome = inspection?.Outcome.ToString().ToLowerInvariant(),
            InspectionViolations = inspection?.ViolationCounts ?? new Dictionary<string, int>(),
            RedactedSpans = inspection?.RedactedSpans ?? 0,
            BreakGlass = context.Items.ContainsKey(ToolAuthorizationStage.BreakGlassItem),
            EnforcementLevel = context.Items.TryGetValue(EnforcementStage.LevelItem, out var level) && level is EnforcementLevel l ? l.ToString().ToLowerInvariant() : null,
            ComplianceProfiles = policy?.Compliance?.ProfileIds ?? [],
            SourceAddress = required.Contains("sourceAddress") ? context.Http.Connection.RemoteIpAddress?.ToString() ?? "unknown" : null,
            DurationMs = Math.Round(elapsed.TotalMilliseconds, 3),
            CredentialKind = injected is null ? null : InjectedCredentials.Kind,
            CredentialId = injected,
        };
    }

    /// <summary>
    /// Creates the guardrail decision event for a call whose inspection found something (GR-I02): the request event's
    /// identity, trace and target, with the inspection outcome as the decision and the findings by hook and kind.
    /// </summary>
    /// <param name="request">The call's request event.</param>
    /// <returns>The event, or <c>null</c> when inspection found nothing.</returns>
    public static AuditEvent? GuardrailDecision(AuditEvent request) =>
        request.InspectionViolations.Count == 0
            ? null
            : request with
            {
                EventId = Guid.NewGuid(),
                EventType = AuditEventTypes.GuardrailDecision,
                Decision = request.InspectionOutcome ?? "flagged",
                Reason = string.Join(',', request.InspectionViolations.Keys.Order(StringComparer.Ordinal)),
            };
}
