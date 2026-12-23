namespace Registry.Domain.Common;

/// <summary>
/// Marks an aggregate root whose every create, update and delete is written to the immutable audit trail.
/// </summary>
public interface IAuditable
{
    /// <summary>
    /// Stable identifier of the aggregate as it appears in audit events.
    /// </summary>
    string AuditId { get; }

    /// <summary>
    /// Builds a serializable snapshot of the aggregate's full state, used as the audit event's "after" value.
    /// The previous snapshot becomes the next event's "before" value.
    /// </summary>
    /// <returns>A plain object graph safe to serialize to JSON.</returns>
    object ToAuditSnapshot();
}
