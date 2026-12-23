using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Registry.Domain.Agents;
using Registry.Domain.Common;
using Registry.Infrastructure.Persistence;
using Registry.Infrastructure.Serialization;

namespace Registry.Infrastructure.Auditing;

/// <summary>
/// Appends audit events for changed aggregates inside the caller's transaction. A transaction-scoped advisory lock
/// serializes writers so the hash chain stays linear across concurrent requests and replicas.
/// </summary>
/// <param name="db">The context whose changes are being saved.</param>
/// <param name="actor">Identity recorded on each event.</param>
internal sealed class AuditTrailWriter(RegistryDbContext db, IAuditActor actor)
{
    /// <summary>Entity type of agent lifecycle records in the trail.</summary>
    public const string LifecycleEntityType = "AgentLifecycle";

    /// <summary>Arbitrary application-wide key for the audit-chain advisory lock.</summary>
    private const long AuditChainLockKey = 7_311_001;

    /// <summary>
    /// Adds one audit event per changed aggregate. "Before" is the aggregate's previous audit snapshot, so the trail
    /// always shows complete before/after state without relying on change-tracker original values.
    /// </summary>
    /// <param name="entries">Changed aggregates.</param>
    /// <param name="lifecycle">Agent lifecycle events raised by the change, each recorded under its kind (ADR-0012 decision 10).</param>
    /// <param name="occurredAt">Event time, truncated to microseconds.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task AppendAsync(
        IReadOnlyList<EntityEntry<IAuditable>> entries,
        IReadOnlyList<AgentLifecycleEvent> lifecycle,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        var previousHash = await LockChainAsync(cancellationToken);
        foreach (var entry in entries)
        {
            var entityType = entry.Metadata.ClrType.Name;
            var entityId = entry.Entity.AuditId;
            var before = await LatestSnapshotAsync(entityType, entityId, cancellationToken);
            var after = entry.State == EntityState.Deleted ? null : RegistryJson.Serialize(entry.Entity.ToAuditSnapshot());

            var auditEvent = AuditEvent.Create(occurredAt, actor.ActorId, ActionFor(entry.State), entityType, entityId, before, after, previousHash);
            db.AuditEvents.Add(auditEvent);
            previousHash = auditEvent.Hash;
        }

        foreach (var lifecycleEvent in lifecycle)
        {
            var after = RegistryJson.Serialize(new { lifecycleEvent.AgentId, lifecycleEvent.Kind, lifecycleEvent.Detail, lifecycleEvent.OccurredAt });
            var auditEvent = AuditEvent.Create(occurredAt, actor.ActorId, lifecycleEvent.Kind, LifecycleEntityType, lifecycleEvent.AgentId.ToString(), null, after, previousHash);
            db.AuditEvents.Add(auditEvent);
            previousHash = auditEvent.Hash;
        }
    }

    /// <summary>
    /// Adds one audit event for something that is not an aggregate change (e.g. a component's effective controls).
    /// "Before" is the previous record for the same entity, as for aggregates.
    /// </summary>
    /// <param name="entityType">Recorded entity type.</param>
    /// <param name="entityId">Recorded entity id.</param>
    /// <param name="action">Action name.</param>
    /// <param name="after">Snapshot to record (JSON).</param>
    /// <param name="occurredAt">Event time, truncated to microseconds.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task AppendRecordAsync(string entityType, string entityId, string action, string after, DateTimeOffset occurredAt, CancellationToken cancellationToken)
    {
        var previousHash = await LockChainAsync(cancellationToken);
        var before = await LatestSnapshotAsync(entityType, entityId, cancellationToken);
        db.AuditEvents.Add(AuditEvent.Create(occurredAt, actor.ActorId, action, entityType, entityId, before, after, previousHash));
    }

    /// <summary>
    /// Takes the chain lock for this transaction and returns the hash of the last event.
    /// </summary>
    private async Task<string> LockChainAsync(CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({AuditChainLockKey})", cancellationToken);
        return await db.AuditEvents.AsNoTracking()
            .OrderByDescending(e => e.Sequence)
            .Select(e => e.Hash)
            .FirstOrDefaultAsync(cancellationToken) ?? AuditHasher.GenesisHash;
    }

    /// <summary>
    /// Returns the most recent "after" snapshot recorded for an aggregate.
    /// </summary>
    private Task<string?> LatestSnapshotAsync(string entityType, string entityId, CancellationToken cancellationToken) =>
        db.AuditEvents.AsNoTracking()
            .Where(e => e.EntityType == entityType && e.EntityId == entityId)
            .OrderByDescending(e => e.Sequence)
            .Select(e => e.After)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Maps an EF entity state to the audit action name.
    /// </summary>
    private static string ActionFor(EntityState state) => state switch
    {
        EntityState.Added => "created",
        EntityState.Deleted => "deleted",
        _ => "updated",
    };
}
