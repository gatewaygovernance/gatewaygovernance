namespace Registry.Contracts.Audit;

/// <summary>An immutable registry audit event.</summary>
/// <param name="Sequence">Monotonic sequence number.</param>
/// <param name="OccurredAt">Event time.</param>
/// <param name="ActorId">Identity that made the change.</param>
/// <param name="Action">created / updated / deleted.</param>
/// <param name="EntityType">Aggregate type.</param>
/// <param name="EntityId">Aggregate id.</param>
/// <param name="Before">JSON snapshot before the change, or <c>null</c>.</param>
/// <param name="After">JSON snapshot after the change, or <c>null</c>.</param>
/// <param name="Hash">Chain hash of this event.</param>
public sealed record AuditEventDto(
    long Sequence,
    DateTimeOffset OccurredAt,
    string ActorId,
    string Action,
    string EntityType,
    string EntityId,
    string? Before,
    string? After,
    string Hash);

/// <summary>Result of verifying the audit hash chain.</summary>
/// <param name="Intact">Whether every event's hash and link verified.</param>
/// <param name="EventsVerified">Number of events checked.</param>
/// <param name="FirstBrokenSequence">Sequence of the first event that failed verification, or <c>null</c>.</param>
public sealed record AuditVerificationResult(bool Intact, long EventsVerified, long? FirstBrokenSequence);
