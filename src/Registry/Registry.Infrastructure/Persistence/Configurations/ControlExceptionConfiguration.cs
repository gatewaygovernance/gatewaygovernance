using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Registry.Domain.Controls;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Persistence mapping for control exceptions (ADR-0011): one row per exception, unique by reference.
/// </summary>
internal sealed class ControlExceptionConfiguration : IEntityTypeConfiguration<ControlException>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<ControlException> builder)
    {
        builder.ToTable("control_exceptions");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Reference).HasMaxLength(64);
        builder.HasIndex(e => e.Reference).IsUnique();
        builder.Property(e => e.Component).HasMaxLength(64);
        builder.Property(e => e.ControlId).HasMaxLength(16);
        builder.Property(e => e.TargetKind).HasMaxLength(16);
        builder.Property(e => e.TargetName).HasMaxLength(200);
        builder.Property(e => e.Reason).HasMaxLength(2000);
        builder.Property(e => e.RequestedBy).HasMaxLength(200);
        builder.Property(e => e.DecidedBy).HasMaxLength(200);
        builder.Property(e => e.DecisionReason).HasMaxLength(2000);
        builder.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        builder.HasXminConcurrencyToken();
    }
}
