using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Observability.Core.Security;
using Platform.Audit;

namespace Observability.Api.Security;

/// <summary>
/// Audits every access to trace data (CP-05, OB-S02, AU-03): trace reads, searches, content views, exports and pack
/// changes and replays, with the viewer's identity, sent once to the SIEM through the fail-closed sink. Nothing here carries
/// content.
/// </summary>
/// <param name="sink">Audit sink.</param>
/// <param name="clock">Time source.</param>
public sealed class AccessAudit([FromKeyedServices(AccessAudit.SinkName)] EventSink sink, TimeProvider clock)
{
    /// <summary>Audit configuration section and sink key.</summary>
    public const string SinkName = "Audit";

    /// <summary>Source name on every event.</summary>
    public const string Source = "observability";

    /// <summary>Reading one trace.</summary>
    public const string TraceRead = "trace.read";

    /// <summary>Searching traces.</summary>
    public const string TraceSearch = "trace.search";

    /// <summary>Viewing captured content.</summary>
    public const string ContentView = "content.view";

    /// <summary>Exporting traces as dataset items.</summary>
    public const string Export = "trace.export";

    /// <summary>Changing a pack.</summary>
    public const string PackChange = "pack.change";

    /// <summary>Replaying a trace on another deployment.</summary>
    public const string Replay = "trace.replay";

    /// <summary>A vulnerability scan was reported.</summary>
    public const string HealthReport = "health.report";

    /// <summary>Whether the sink accepts events; content is not shown when it does not.</summary>
    public bool IsAccepting => sink.IsAccepting;

    /// <summary>
    /// Records an access.
    /// </summary>
    /// <param name="user">Viewer.</param>
    /// <param name="operation">What they did.</param>
    /// <param name="decision"><c>allow</c> or <c>deny</c>.</param>
    /// <param name="traceId">Trace, if one.</param>
    /// <param name="agentId">Agent, if one.</param>
    /// <param name="reason">Why it was refused, if it was.</param>
    /// <param name="criteria">What a search looked for (pseudonymous dimensions only), so the SIEM can show whose activity was viewed.</param>
    /// <returns><c>true</c> when the sink accepted the event.</returns>
    public bool Record(ClaimsPrincipal user, string operation, string decision, string? traceId = null, Guid? agentId = null, string? reason = null, string? criteria = null) =>
        sink.TryRecord(new AuditEvent
        {
            Timestamp = clock.GetUtcNow(),
            Source = Source,
            EventType = AuditEventTypes.ObservabilityAccess,
            Decision = decision,
            Reason = reason,
            Operation = operation,
            ActorId = user.Subject(),
            TraceId = traceId,
            AgentId = agentId,
            After = criteria,
        });
}
