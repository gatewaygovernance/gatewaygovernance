using Microsoft.EntityFrameworkCore;
using Registry.Domain.Agents;
using Registry.Domain.Attestations;
using Registry.Domain.BreakGlass;
using Registry.Domain.Catalog;
using Registry.Domain.Common;
using Registry.Domain.Contracts;
using Registry.Domain.Controls;
using Registry.Domain.Lifecycle;
using Registry.Domain.Models;
using Registry.Domain.People;
using Registry.Domain.Personas;
using Registry.Domain.Risk;
using Registry.Domain.Themes;
using Registry.Domain.Vendors;
using Registry.Infrastructure.Auditing;
using Registry.Infrastructure.AuditPipeline;
using Registry.Infrastructure.Reconciliation;
using Registry.Infrastructure.Compliance;
using Registry.Infrastructure.Enforcement;
using Registry.Infrastructure.Outbox;
using Registry.Infrastructure.Serialization;

namespace Registry.Infrastructure.Persistence;

/// <summary>
/// EF Core context for the registry. Every save that changes an auditable aggregate runs in a transaction that also
/// appends hash-chained audit events and outbox messages, so the change, its audit record and its integration event
/// commit or roll back together.
/// </summary>
/// <param name="options">Context options.</param>
/// <param name="actor">Identity recorded on audit events.</param>
/// <param name="clock">Time source for audit timestamps.</param>
public sealed class RegistryDbContext(DbContextOptions<RegistryDbContext> options, IAuditActor actor, TimeProvider clock)
    : DbContext(options)
{
    /// <summary>Gateway credentials, stored as hashes (ADR-0016).</summary>
    public DbSet<GatewayCredential> GatewayCredentials => Set<GatewayCredential>();

    /// <summary>The model catalog (ADR-0016).</summary>
    public DbSet<AiModel> Models => Set<AiModel>();

    /// <summary>Agent evaluation results (ADR-0016).</summary>
    public DbSet<AgentEvaluation> AgentEvaluations => Set<AgentEvaluation>();

    /// <summary>Recertification decisions (ADR-0012).</summary>
    public DbSet<Recertification> Recertifications => Set<Recertification>();

    /// <summary>Credential revocations for retirement and sponsor departure (ADR-0012).</summary>
    public DbSet<CredentialRevocation> CredentialRevocations => Set<CredentialRevocation>();

    /// <summary>People who hold agent roles.</summary>
    public DbSet<Person> Persons => Set<Person>();

    /// <summary>Business theme taxonomy.</summary>
    public DbSet<BusinessTheme> Themes => Set<BusinessTheme>();

    /// <summary>Vendors and their agreements.</summary>
    public DbSet<Vendor> Vendors => Set<Vendor>();

    /// <summary>Registered agents.</summary>
    public DbSet<Agent> Agents => Set<Agent>();

    /// <summary>Risk assessments and approvals.</summary>
    public DbSet<RiskAssessment> RiskAssessments => Set<RiskAssessment>();

    /// <summary>Identity attestations.</summary>
    public DbSet<Attestation> Attestations => Set<Attestation>();

    /// <summary>MCP server catalog.</summary>
    public DbSet<McpServer> McpServers => Set<McpServer>();

    /// <summary>Versioned access contracts.</summary>
    public DbSet<AccessContract> AccessContracts => Set<AccessContract>();

    /// <summary>Break-glass (emergency access) grants.</summary>
    public DbSet<BreakGlassGrant> BreakGlassGrants => Set<BreakGlassGrant>();

    /// <summary>Mirror of gateway enforcement actions.</summary>
    public DbSet<EnforcementRecord> EnforcementRecords => Set<EnforcementRecord>();

    /// <summary>Approved deviations from component controls (ADR-0011).</summary>
    public DbSet<ControlException> ControlExceptions => Set<ControlException>();

    /// <summary>Personas agents act for (ADR-0012).</summary>
    public DbSet<Persona> Personas => Set<Persona>();

    /// <summary>Applied compliance profile versions.</summary>
    public DbSet<ComplianceProfileRecord> ComplianceProfiles => Set<ComplianceProfileRecord>();

    /// <summary>Append-only audit trail.</summary>
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    /// <summary>Gateway invocation audit (development query store).</summary>
    public DbSet<InvocationAuditRecord> InvocationAudit => Set<InvocationAuditRecord>();

    /// <summary>Registry trail export progress.</summary>
    public DbSet<AuditExportWatermark> AuditExportWatermarks => Set<AuditExportWatermark>();

    /// <summary>Reconciliation runs.</summary>
    public DbSet<ReconciliationRun> ReconciliationRuns => Set<ReconciliationRun>();

    /// <summary>Recorded audit queries.</summary>
    public DbSet<AuditQueryRecord> AuditQueries => Set<AuditQueryRecord>();

    /// <summary>Transactional outbox.</summary>
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    /// <summary>
    /// Saves changes, writing audit events and outbox messages in the same transaction.
    /// </summary>
    /// <param name="acceptAllChangesOnSuccess">Whether to accept tracked changes after a successful save.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Number of state entries written.</returns>
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ChangeTracker.DetectChanges();
        var changed = ChangeTracker.Entries<IAuditable>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();

        // A lifecycle event can stand alone (a refused credential issuance changes nothing), and is still audited.
        var lifecycle = ChangeTracker.Entries<AggregateRoot>().SelectMany(e => e.Entity.DomainEvents.OfType<AgentLifecycleEvent>()).ToList();
        if (changed.Count == 0 && lifecycle.Count == 0)
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        await using var transaction = Database.CurrentTransaction is null
            ? await Database.BeginTransactionAsync(cancellationToken)
            : null;

        var occurredAt = AuditHasher.TruncateToMicroseconds(clock.GetUtcNow());
        await new AuditTrailWriter(this, actor).AppendAsync(changed, lifecycle, occurredAt, cancellationToken);
        OutboxWriter.Collect(this);

        var written = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return written;
    }

    /// <summary>
    /// Records an audit event that is not an aggregate change (e.g. a component's effective controls) in its own
    /// transaction, on the same hash chain as every change.
    /// </summary>
    /// <param name="entityType">Recorded entity type.</param>
    /// <param name="entityId">Recorded entity id.</param>
    /// <param name="action">Action name.</param>
    /// <param name="snapshot">Snapshot to record.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the event is committed.</returns>
    public async Task RecordAsync(string entityType, string entityId, string action, object snapshot, CancellationToken cancellationToken)
    {
        await using var transaction = await Database.BeginTransactionAsync(cancellationToken);
        var occurredAt = AuditHasher.TruncateToMicroseconds(clock.GetUtcNow());
        await new AuditTrailWriter(this, actor).AppendRecordAsync(entityType, entityId, action, RegistryJson.Serialize(snapshot), occurredAt, cancellationToken);
        await base.SaveChangesAsync(true, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Synchronous saves are not supported because they would bypass the asynchronous audit pipeline.
    /// </summary>
    /// <param name="acceptAllChangesOnSuccess">Unused.</param>
    /// <returns>Never returns.</returns>
    /// <exception cref="NotSupportedException">Always.</exception>
    public override int SaveChanges(bool acceptAllChangesOnSuccess) =>
        throw new NotSupportedException("Use SaveChangesAsync so changes are audited.");

    /// <summary>
    /// Applies every <see cref="IEntityTypeConfiguration{TEntity}"/> in this assembly.
    /// </summary>
    /// <param name="modelBuilder">Model builder.</param>
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(RegistryDbContext).Assembly);
}
