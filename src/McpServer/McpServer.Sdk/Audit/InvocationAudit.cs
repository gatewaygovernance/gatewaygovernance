using System.Diagnostics;
using McpServer.Sdk.Errors;
using McpServer.Sdk.Identity;
using McpServer.Sdk.Pipeline;
using McpServer.Sdk.Projection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Platform.Audit;

namespace McpServer.Sdk.Audit;

/// <summary>
/// Audits every tool call, prompt and resource read (MS-07): agent identity, the person where present, persona, the
/// capability, data classes touched and delivered, and
/// outcome, joined to the gateway's record by trace id. The event schema has no field for arguments, results or tokens.
/// The sink is fail-closed: when it cannot accept events, calls are refused rather than run unaudited.
/// </summary>
/// <param name="options">Connector options.</param>
/// <param name="sink">The audit sink.</param>
/// <param name="clock">Time source.</param>
public sealed class InvocationAudit(IOptions<ConnectorOptions> options, [FromKeyedServices(InvocationAudit.SinkName)] EventSink sink, TimeProvider clock)
{
    /// <summary>Audit configuration section and sink key.</summary>
    public const string SinkName = "Audit";

    /// <summary>Source name on every event.</summary>
    public const string Source = "mcp-server";

    private readonly ConnectorOptions _options = options.Value;

    /// <summary>
    /// Refuses the call when audit cannot be recorded.
    /// </summary>
    /// <exception cref="McpServerDenial">When the sink is not accepting events.</exception>
    public void EnsureAccepting()
    {
        if (!sink.IsAccepting) throw McpServerDenial.Unavailable(McpServerReasons.AuditUnavailable, "Audit cannot be recorded, so the call is refused.");
    }

    /// <summary>
    /// Records an authorized call's outcome.
    /// </summary>
    /// <param name="call">The call.</param>
    /// <param name="decision">Decision (<see cref="AuditDecisions"/>).</param>
    /// <param name="reason">Failure reason, if any.</param>
    /// <param name="duration">Time in the connector.</param>
    /// <param name="removed">Properties removed by projection and de-identification.</param>
    /// <param name="delivered">Data classes that left the connector: identifiers' classes only when re-identified.</param>
    public void Record(McpCall call, string decision, string? reason, TimeSpan duration, ProjectionCounts removed, IReadOnlyList<string> delivered) =>
        sink.TryRecord(Base(call.Caller, call.Capability.Name, decision, reason) with
        {
            Method = call.Capability.Method,
            AgentId = call.Policy.AgentId,
            DataClasses = call.Capability.DataClasses,
            ObservedDataClasses = delivered,
            SensitiveCategories = call.Catalog.SensitiveCategories,
            RedactedSpans = removed.Removed,
            DurationMs = duration.TotalMilliseconds,
            UpstreamMs = call.Upstream.TotalMilliseconds,
        });

    /// <summary>
    /// Records a refusal before the tool ran.
    /// </summary>
    /// <param name="caller">The caller, when authentication succeeded.</param>
    /// <param name="method">MCP method.</param>
    /// <param name="tool">Tool name, when known.</param>
    /// <param name="denial">The refusal.</param>
    public void RecordDenial(McpCaller? caller, string? method, string? tool, McpServerDenial denial) =>
        sink.TryRecord(Base(caller, tool, denial.Decision, denial.Reason) with
        {
            Method = method,
        });

    /// <summary>
    /// Builds the fields every event carries.
    /// </summary>
    private AuditEvent Base(McpCaller? caller, string? tool, string decision, string? reason) => new()
    {
        Timestamp = clock.GetUtcNow(),
        Source = Source,
        EventType = AuditEventTypes.McpServerCall,
        Decision = decision,
        Reason = reason,
        TraceId = Activity.Current?.TraceId.ToString(),
        Environment = _options.Environment,
        AgentPrincipal = caller?.AgentPrincipal,
        AgentProvider = caller?.AgentProvider,
        SubjectId = caller?.Subject.Subject,
        SubjectProvider = caller?.Subject.ProviderId,
        Persona = caller?.Subject.Persona,
        Method = "tools/call",
        Tool = tool,
        ServerKey = _options.Key,
        ServerVersion = _options.Version,
    };
}
