using System.Diagnostics;
using Agent.Sdk.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Platform.Audit;

namespace Agent.Sdk.State;

/// <summary>
/// Audits the agent's use of conversation state (AR-05: every read and write with agent identity, subject and trace id)
/// and its handoffs (AR-F13 to AR-F15). Events carry identifiers and reasons, never conversation content.
/// </summary>
/// <param name="options">Agent options.</param>
/// <param name="sink">The audit sink.</param>
/// <param name="clock">Time source.</param>
public sealed class ContextAudit(IOptions<AgentOptions> options, [FromKeyedServices(ContextAudit.SinkName)] EventSink sink, TimeProvider clock)
{
    /// <summary>Audit configuration section and sink key.</summary>
    public const string SinkName = "Audit";

    /// <summary>Source name on every event.</summary>
    public const string Source = "agent";

    /// <summary>A conversation was read.</summary>
    public const string Read = "read";

    /// <summary>A conversation was written.</summary>
    public const string Write = "write";

    /// <summary>A person's state was deleted on request.</summary>
    public const string Delete = "delete";

    /// <summary>Whether audit can be recorded; the agent refuses turns it cannot audit.</summary>
    public bool IsAccepting => sink.IsAccepting;

    /// <summary>
    /// Records a state operation.
    /// </summary>
    /// <param name="caller">The person.</param>
    /// <param name="operation"><see cref="Read"/>, <see cref="Write"/> or <see cref="Delete"/>.</param>
    /// <param name="conversationId">Conversation, if one.</param>
    public void Record(AgentCaller caller, string operation, string? conversationId) =>
        sink.TryRecord(Base(AuditEventTypes.AgentContext, AuditDecisions.Allow, operation) with
        {
            SubjectId = caller.Subject.Subject,
            SubjectProvider = caller.Subject.ProviderId,
            Persona = caller.Persona,
            EntityType = "conversation",
            EntityId = conversationId,
        });

    /// <summary>
    /// Records a handoff step.
    /// </summary>
    /// <param name="step">What happened (e.g. <c>raised:guardrail_block</c>, <c>acknowledged</c>, <c>fallback:hold</c>, <c>resumed</c>).</param>
    /// <param name="handoffId">Handoff id.</param>
    /// <param name="persona">The person's persona.</param>
    /// <param name="actor">The staff member who acted, for acknowledgement and resumption (AU-01).</param>
    public void RecordHandoff(string step, string handoffId, string? persona, string? actor = null) =>
        sink.TryRecord(Base(AuditEventTypes.AgentHandoff, AuditDecisions.Allow, step) with
        {
            Persona = persona,
            ActorId = actor,
            EntityType = "handoff",
            EntityId = handoffId,
        });

    /// <summary>
    /// Builds the fields every event carries.
    /// </summary>
    private AuditEvent Base(string type, string decision, string reason) => new()
    {
        Timestamp = clock.GetUtcNow(),
        Source = Source,
        EventType = type,
        Decision = decision,
        Reason = reason,
        TraceId = Activity.Current?.TraceId.ToString(),
        Environment = options.Value.Environment,
        AgentPrincipal = options.Value.Key,
    };
}
