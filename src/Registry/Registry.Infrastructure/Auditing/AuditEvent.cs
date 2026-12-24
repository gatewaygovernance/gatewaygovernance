namespace Registry.Infrastructure.Auditing;

/// <summary>
/// One append-only row of the registry audit trail (registry-audit-trail, registry-audit-retention). The table rejects UPDATE, DELETE and TRUNCATE at the
/// database level, and the hash chain makes any out-of-band modification detectable.
/// </summary>
public sealed class AuditEvent
{
    /// <summary>Required by EF Core for materialization.</summary>
    private AuditEvent()
    {
    }

    /// <summary>Database-assigned monotonic sequence; defines chain order.</summary>
    public long Sequence { get; private set; }

    /// <summary>Event time (microsecond precision, UTC).</summary>
    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>Identity that made the change.</summary>
    public string ActorId { get; private set; } = string.Empty;

    /// <summary>created / updated / deleted.</summary>
    public string Action { get; private set; } = string.Empty;

    /// <summary>Aggregate type name.</summary>
    public string EntityType { get; private set; } = string.Empty;

    /// <summary>Aggregate identifier.</summary>
    public string EntityId { get; private set; } = string.Empty;

    /// <summary>JSON snapshot before the change, or <c>null</c> on create.</summary>
    public string? Before { get; private set; }

    /// <summary>JSON snapshot after the change, or <c>null</c> on delete.</summary>
    public string? After { get; private set; }

    /// <summary>Hash of the preceding event.</summary>
    public string PreviousHash { get; private set; } = string.Empty;

    /// <summary>Hash of this event.</summary>
    public string Hash { get; private set; } = string.Empty;

    /// <summary>
    /// Creates an event and computes its chain hash.
    /// </summary>
    /// <param name="occurredAt">Event time, truncated to microseconds.</param>
    /// <param name="actorId">Actor identity.</param>
    /// <param name="action">Action name.</param>
    /// <param name="entityType">Aggregate type.</param>
    /// <param name="entityId">Aggregate id.</param>
    /// <param name="before">Snapshot before the change.</param>
    /// <param name="after">Snapshot after the change.</param>
    /// <param name="previousHash">Hash of the preceding event.</param>
    /// <returns>The new event.</returns>
    public static AuditEvent Create(
        DateTimeOffset occurredAt,
        string actorId,
        string action,
        string entityType,
        string entityId,
        string? before,
        string? after,
        string previousHash)
    {
        var auditEvent = new AuditEvent
        {
            OccurredAt = occurredAt,
            ActorId = actorId,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            Before = before,
            After = after,
            PreviousHash = previousHash,
        };
        auditEvent.Hash = auditEvent.ComputeExpectedHash();
        return auditEvent;
    }

    /// <summary>
    /// Recomputes the hash from the stored fields, for chain verification.
    /// </summary>
    /// <returns>The hash the event should have.</returns>
    public string ComputeExpectedHash() =>
        AuditHasher.Compute(PreviousHash, OccurredAt, ActorId, Action, EntityType, EntityId, Before, After);
}
