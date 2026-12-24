using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Registry.Infrastructure.AuditPipeline;
using Registry.Infrastructure.Reconciliation;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="InvocationAuditRecord"/> to <c>invocation_audit</c> (append-only by trigger), indexed for the
/// call-audit query shapes.
/// </summary>
internal sealed class InvocationAuditRecordConfiguration : IEntityTypeConfiguration<InvocationAuditRecord>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<InvocationAuditRecord> builder)
    {
        builder.ToTable("invocation_audit");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).UseIdentityAlwaysColumn();
        builder.HasIndex(r => r.EventId).IsUnique();
        builder.Property(r => r.Decision).HasMaxLength(InvocationAuditRecord.MaxDecisionLength);
        builder.Property(r => r.SubjectId).HasMaxLength(InvocationAuditRecord.MaxNameLength);
        builder.Property(r => r.Tool).HasMaxLength(InvocationAuditRecord.MaxNameLength);
        builder.Property(r => r.Document).HasColumnType("jsonb");
        builder.HasIndex(r => r.Timestamp);
        builder.HasIndex(r => new { r.AgentId, r.Timestamp });
        builder.HasIndex(r => new { r.Tool, r.Timestamp });
        builder.HasIndex(r => new { r.SubjectId, r.Timestamp });
    }
}

/// <summary>
/// Maps <see cref="AuditExportWatermark"/> to <c>audit_export_watermark</c>.
/// </summary>
internal sealed class AuditExportWatermarkConfiguration : IEntityTypeConfiguration<AuditExportWatermark>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<AuditExportWatermark> builder)
    {
        builder.ToTable("audit_export_watermark");
        builder.HasKey(w => w.Id);
        builder.Property(w => w.Id).ValueGeneratedNever();
    }
}

/// <summary>
/// Maps <see cref="ReconciliationRun"/> to <c>reconciliation_runs</c> (append-only by trigger).
/// </summary>
internal sealed class ReconciliationRunConfiguration : IEntityTypeConfiguration<ReconciliationRun>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<ReconciliationRun> builder)
    {
        builder.ToTable("reconciliation_runs");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Sources).HasMaxLength(500);
        builder.Property(r => r.Drifts).HasColumnType("jsonb");
        builder.HasIndex(r => r.RunAt);
    }
}

/// <summary>
/// Maps <see cref="AuditQueryRecord"/> to <c>audit_queries</c> (append-only by trigger).
/// </summary>
internal sealed class AuditQueryRecordConfiguration : IEntityTypeConfiguration<AuditQueryRecord>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<AuditQueryRecord> builder)
    {
        builder.ToTable("audit_queries");
        builder.HasKey(q => q.Id);
        builder.Property(q => q.RequestedBy).HasMaxLength(200);
        builder.Property(q => q.Filters).HasColumnType("jsonb");
        builder.HasIndex(q => q.ExecutedAt);
    }
}
