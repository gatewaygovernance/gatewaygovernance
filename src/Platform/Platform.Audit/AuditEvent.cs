using System.Text.Json.Serialization;

namespace Platform.Audit;

/// <summary>
/// One audit record (call-audit, plan item 4.7), shared by gateways and the registry and written to write-once storage.
/// It describes <i>who</i> did <i>what</i> to <i>which</i> tool or entity and <i>what was decided</i>. It never carries
/// tool arguments, tool results or tokens: inspection outcomes are counts by finding kind, not content.
/// </summary>
public sealed record AuditEvent
{
    /// <summary>Current schema version.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Schema version.</summary>
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>Unique event id.</summary>
    public Guid EventId { get; init; } = Guid.NewGuid();

    /// <summary>When the decision was made.</summary>
    public DateTimeOffset Timestamp { get; init; }

    /// <summary>Emitting component (<c>mcp-gateway</c>, <c>llm-gateway</c>, <c>registry</c>).</summary>
    public required string Source { get; init; }

    /// <summary>Event type (see <see cref="AuditEventTypes"/>).</summary>
    public required string EventType { get; init; }

    /// <summary>Decision (see <see cref="AuditDecisions"/>).</summary>
    public required string Decision { get; init; }

    /// <summary>Machine-readable reason for a denial or error.</summary>
    public string? Reason { get; init; }

    /// <summary>W3C trace id.</summary>
    public string? TraceId { get; init; }

    /// <summary>Deployment environment.</summary>
    public string? Environment { get; init; }

    /// <summary>Registry agent id.</summary>
    public Guid? AgentId { get; init; }

    /// <summary>Agent identity principal (validated actor token).</summary>
    public string? AgentPrincipal { get; init; }

    /// <summary>Identity provider that validated the agent.</summary>
    public string? AgentProvider { get; init; }

    /// <summary>Human subject principal (validated subject token).</summary>
    public string? SubjectId { get; init; }

    /// <summary>Identity provider that validated the subject.</summary>
    public string? SubjectProvider { get; init; }

    /// <summary>Subject persona.</summary>
    public string? Persona { get; init; }

    /// <summary>MCP method (e.g. <c>tools/call</c>).</summary>
    public string? Method { get; init; }

    /// <summary>Tool name as exposed to the agent.</summary>
    public string? Tool { get; init; }

    /// <summary>Catalog key of the MCP server.</summary>
    public string? ServerKey { get; init; }

    /// <summary>Server version.</summary>
    public string? ServerVersion { get; init; }

    /// <summary>Data classes the tool touches (from the catalog).</summary>
    public IReadOnlyList<string> DataClasses { get; init; } = [];

    /// <summary>Sensitive data categories implied by the data classes.</summary>
    public IReadOnlyList<string> SensitiveCategories { get; init; } = [];

    /// <summary>Data classes inspection observed in the result.</summary>
    public IReadOnlyList<string> ObservedDataClasses { get; init; } = [];

    /// <summary>Inspection outcome (<c>passed</c>, <c>flagged</c>, <c>redacted</c>, <c>blocked</c>).</summary>
    public string? InspectionOutcome { get; init; }

    /// <summary>Inspection violations by hook and finding kind (counts only).</summary>
    public IReadOnlyDictionary<string, int> InspectionViolations { get; init; } = new Dictionary<string, int>();

    /// <summary>Number of masked spans.</summary>
    public int RedactedSpans { get; init; }

    /// <summary>Whether a break-glass grant authorized the call.</summary>
    public bool BreakGlass { get; init; }

    /// <summary>Enforcement level in force (<c>normal</c>, <c>throttled</c>, ...).</summary>
    public string? EnforcementLevel { get; init; }

    /// <summary>Active compliance profiles.</summary>
    public IReadOnlyList<string> ComplianceProfiles { get; init; } = [];

    /// <summary>Client address, recorded only when an active profile requires it.</summary>
    public string? SourceAddress { get; init; }

    /// <summary>Processing time in milliseconds.</summary>
    public double? DurationMs { get; init; }

    /// <summary>Registry events: who made the change.</summary>
    public string? ActorId { get; init; }

    /// <summary>Registry events: changed entity type.</summary>
    public string? EntityType { get; init; }

    /// <summary>Registry events: changed entity id.</summary>
    public string? EntityId { get; init; }

    /// <summary>Registry events: configuration snapshot before the change (registry metadata, never tool payloads).</summary>
    public string? Before { get; init; }

    /// <summary>Registry events: configuration snapshot after the change.</summary>
    public string? After { get; init; }

    /// <summary>Registry events: position and hash in the registry's tamper-evident chain.</summary>
    public long? ChainSequence { get; init; }

    /// <summary>Registry events: chain hash.</summary>
    public string? ChainHash { get; init; }

    /// <summary>LLM requests: how the agent authenticated (<c>virtual-key</c> or <c>workload</c>).</summary>
    public string? CredentialKind { get; init; }

    /// <summary>LLM requests: a fingerprint of the virtual key (a SHA-256 prefix, never the key).</summary>
    public string? CredentialId { get; init; }

    /// <summary>LLM requests: operation (<c>chat</c>, <c>embeddings</c>).</summary>
    public string? Operation { get; init; }

    /// <summary>LLM requests: registry model catalog key.</summary>
    public string? Model { get; init; }

    /// <summary>LLM requests: catalog model version.</summary>
    public string? ModelVersion { get; init; }

    /// <summary>LLM requests: provider binding that served the call (adapter and region).</summary>
    public string? ProviderBinding { get; init; }

    /// <summary>LLM requests: model id the provider was asked for.</summary>
    public string? UpstreamModel { get; init; }

    /// <summary>LLM requests: whether the response was streamed.</summary>
    public bool? Stream { get; init; }

    /// <summary>LLM requests: why generation stopped (<c>stop</c>, <c>length</c>, <c>tool_calls</c>, ...).</summary>
    public string? FinishReason { get; init; }

    /// <summary>LLM requests: input tokens, as the provider reported them.</summary>
    public long? InputTokens { get; init; }

    /// <summary>LLM requests: output tokens, including reasoning tokens.</summary>
    public long? OutputTokens { get; init; }

    /// <summary>LLM requests: input tokens served from the provider's cache.</summary>
    public long? CachedInputTokens { get; init; }

    /// <summary>LLM requests: cost of the call at the binding's prices.</summary>
    public decimal? Cost { get; init; }

    /// <summary>LLM requests: currency of <see cref="Cost"/>.</summary>
    public string? Currency { get; init; }

    /// <summary>LLM requests: utilization (0-1) of the most-consumed applicable budget after the call.</summary>
    public double? BudgetUtilization { get; init; }

    /// <summary>LLM requests: time spent waiting for the provider, in milliseconds.</summary>
    public double? UpstreamMs { get; init; }

    /// <summary>LLM requests: time to the first streamed token, in milliseconds.</summary>
    public double? TimeToFirstTokenMs { get; init; }

    /// <summary>LLM requests: response id returned to the agent.</summary>
    public string? RequestId { get; init; }

    /// <summary>LLM requests: whether a binding failed and the call fell back to another binding of the same model.</summary>
    public bool? FailedOver { get; init; }

    /// <summary>LLM requests: the prompt version the agent declared (<c>X-Prompt-Version</c>), for AU-02 traceability.</summary>
    public string? PromptVersion { get; init; }

    /// <summary>
    /// Whether the event matters to security monitoring (SIEM, MG-I02): any non-allow decision, any inspection
    /// violation, break-glass use, a migration shadow-mode or audit-mode would-be denial, or a change in the
    /// controls a component enforces.
    /// </summary>
    [JsonIgnore]
    public bool IsSecurityRelevant =>
        Decision != AuditDecisions.Allow || BreakGlass || InspectionOutcome is not (null or "passed")
        || Reason?.StartsWith("shadow:", StringComparison.Ordinal) == true
        || Reason?.Contains("audit:", StringComparison.Ordinal) == true
        || EventType is AuditEventTypes.ControlsEffective or AuditEventTypes.GuardrailDecision or AuditEventTypes.IdentityLifecycle;
}

/// <summary>
/// Audit event types.
/// </summary>
public static class AuditEventTypes
{
    /// <summary>An MCP request through the gateway (tool calls, discovery, session setup).</summary>
    public const string McpRequest = "mcp.request";

    /// <summary>A registry configuration change (exported from the registry's chained trail).</summary>
    public const string RegistryChange = "registry.change";

    /// <summary>A component's effective controls, at startup and when an exception ends (ADR-0011); the report is in <c>After</c>.</summary>
    public const string ControlsEffective = "controls.effective";

    /// <summary>A guardrail inspection that found something (GR-I02, ADR-0015): hook findings and the action taken, content-free.</summary>
    public const string GuardrailDecision = "guardrail.decision";

    /// <summary>An agent identity lifecycle event from the registry (ID-I03, ADR-0012); the kind is in <c>Reason</c>.</summary>
    public const string IdentityLifecycle = "identity.lifecycle";

    /// <summary>A model call through the LLM gateway (ADR-0017 decision 9): who, which model, the decision and usage, content-free.</summary>
    public const string LlmRequest = "llm.request";

    /// <summary>A tool call inside an MCP server built on the SDK (ADR-0020, MS-07): agent, person, tool, data classes and outcome, content-free.</summary>
    public const string McpServerCall = "mcp-server.call";

    /// <summary>An agent read, wrote or deleted conversation state (ADR-0021, AR-05); the operation is in <c>Reason</c>.</summary>
    public const string AgentContext = "agent.context";

    /// <summary>An agent handed a task to a person, or a person acknowledged or returned it (ADR-0021, AR-F11 to AR-F15).</summary>
    public const string AgentHandoff = "agent.handoff";

    /// <summary>Someone read traces, viewed captured content, exported traces or changed a pack in the control plane (ADR-0023, CP-05, OB-S02); the action is in <c>Operation</c>.</summary>
    public const string ObservabilityAccess = "observability.access";
}

/// <summary>
/// Audit decisions.
/// </summary>
public static class AuditDecisions
{
    /// <summary>Allowed.</summary>
    public const string Allow = "allow";

    /// <summary>Refused by policy, identity, enforcement or inspection.</summary>
    public const string Deny = "deny";

    /// <summary>Refused by a rate ceiling.</summary>
    public const string Throttle = "throttle";

    /// <summary>Could not be decided or completed (dependency unavailable, backend failure).</summary>
    public const string Error = "error";
}

/// <summary>
/// Maps the field names compliance profiles use in <c>auditRequiredFields</c> to event properties, so a profile can
/// only require fields the schema has (checked in CI) and gateways know which optional fields to populate.
/// </summary>
public static class AuditFields
{
    /// <summary>Profile field name to accessor.</summary>
    public static readonly IReadOnlyDictionary<string, Func<AuditEvent, object?>> All = new Dictionary<string, Func<AuditEvent, object?>>(StringComparer.Ordinal)
    {
        ["agentId"] = e => e.AgentId,
        ["subjectId"] = e => e.SubjectId,
        ["persona"] = e => e.Persona,
        ["tool"] = e => e.Tool,
        ["serverId"] = e => e.ServerKey,
        ["serverVersion"] = e => e.ServerVersion,
        ["dataClasses"] = e => e.DataClasses,
        ["decision"] = e => e.Decision,
        ["traceId"] = e => e.TraceId,
        ["sourceAddress"] = e => e.SourceAddress,
        ["timestamp"] = e => e.Timestamp,
        ["inspectionOutcome"] = e => e.InspectionOutcome,
        ["breakGlass"] = e => e.BreakGlass,
    };

    /// <summary>
    /// Returns required fields that are missing (null or empty) on an event.
    /// </summary>
    /// <param name="auditEvent">Event.</param>
    /// <param name="required">Required field names.</param>
    /// <returns>Missing field names (unknown names count as missing).</returns>
    public static IReadOnlyList<string> Missing(AuditEvent auditEvent, IEnumerable<string> required) =>
        required.Where(name => !All.TryGetValue(name, out var get) || get(auditEvent) is null or "").ToList();
}
