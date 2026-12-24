using System.Text.Json;
using Platform.Audit;
using Platform.Audit.Transports;
using Registry.Domain.Common;

namespace Registry.Infrastructure.AuditPipeline;

/// <summary>
/// A gateway audit event stored for querying (development store; append-only by database trigger). The full event is
/// kept as JSON; the filterable fields are columns.
/// </summary>
public sealed class InvocationAuditRecord
{
    /// <summary>
    /// For EF Core.
    /// </summary>
    private InvocationAuditRecord()
    {
    }

    /// <summary>Ingestion order (keyset pagination).</summary>
    public long Id { get; private set; }

    /// <summary>Event id (unique; re-delivered events are ignored).</summary>
    public Guid EventId { get; private set; }

    /// <summary>Event time.</summary>
    public DateTimeOffset Timestamp { get; private set; }

    /// <summary>Decision.</summary>
    public string Decision { get; private set; } = string.Empty;

    /// <summary>Agent id.</summary>
    public Guid? AgentId { get; private set; }

    /// <summary>Subject principal.</summary>
    public string? SubjectId { get; private set; }

    /// <summary>Tool.</summary>
    public string? Tool { get; private set; }

    /// <summary>The event as JSON.</summary>
    public string Document { get; private set; } = string.Empty;

    /// <summary>Longest stored decision (column size).</summary>
    public const int MaxDecisionLength = 16;

    /// <summary>Longest stored subject or tool (column size).</summary>
    public const int MaxNameLength = 200;

    /// <summary>
    /// Creates a record from an event. Filter columns are clipped to their size so an over-long value cannot make the
    /// row unstorable; the document keeps the event as sent.
    /// </summary>
    /// <param name="auditEvent">Event.</param>
    /// <returns>The record.</returns>
    public static InvocationAuditRecord From(AuditEvent auditEvent) => new()
    {
        EventId = auditEvent.EventId,
        Timestamp = auditEvent.Timestamp,
        Decision = Clip(auditEvent.Decision, MaxDecisionLength) ?? string.Empty,
        AgentId = auditEvent.AgentId,
        SubjectId = Clip(auditEvent.SubjectId, MaxNameLength),
        Tool = Clip(auditEvent.Tool, MaxNameLength),
        Document = JsonSerializer.Serialize(auditEvent, AuditJson.Options),
    };

    /// <summary>
    /// Shortens a value to at most <paramref name="max"/> characters.
    /// </summary>
    private static string? Clip(string? value, int max) => value is { Length: var length } && length > max ? value[..max] : value;

    /// <summary>
    /// Returns the stored event.
    /// </summary>
    /// <returns>The event.</returns>
    public AuditEvent ToEvent() => JsonSerializer.Deserialize<AuditEvent>(Document, AuditJson.Options)!;
}

/// <summary>
/// Progress of the registry trail export (single row).
/// </summary>
public sealed class AuditExportWatermark
{
    /// <summary>Row id (always 1).</summary>
    public int Id { get; private set; } = 1;

    /// <summary>Last exported trail sequence.</summary>
    public long LastSequence { get; private set; }

    /// <summary>
    /// Moves the watermark forward.
    /// </summary>
    /// <param name="sequence">Last exported sequence.</param>
    public void Advance(long sequence) => LastSequence = Math.Max(LastSequence, sequence);
}

/// <summary>
/// One query of the invocation audit (call-audit: queries are themselves audited). Saving it appends a chained entry to the
/// registry trail; the table is append-only.
/// </summary>
public sealed class AuditQueryRecord : IAuditable
{
    /// <summary>
    /// For EF Core.
    /// </summary>
    private AuditQueryRecord()
    {
    }

    /// <summary>Id.</summary>
    public Guid Id { get; private set; }

    /// <summary>Who ran the query.</summary>
    public string RequestedBy { get; private set; } = string.Empty;

    /// <summary>When.</summary>
    public DateTimeOffset ExecutedAt { get; private set; }

    /// <summary>The filters (JSON).</summary>
    public string Filters { get; private set; } = string.Empty;

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Records a query.
    /// </summary>
    /// <param name="requestedBy">Requester.</param>
    /// <param name="executedAt">Time.</param>
    /// <param name="filters">Filters.</param>
    /// <returns>The record.</returns>
    public static AuditQueryRecord Create(string requestedBy, DateTimeOffset executedAt, object filters) => new()
    {
        Id = Guid.NewGuid(),
        RequestedBy = requestedBy,
        ExecutedAt = executedAt,
        Filters = JsonSerializer.Serialize(filters, AuditJson.Options),
    };

    /// <inheritdoc />
    public object ToAuditSnapshot() => new { RequestedBy, ExecutedAt, Filters };
}
