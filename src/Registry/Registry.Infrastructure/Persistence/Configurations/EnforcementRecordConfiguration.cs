using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Registry.Infrastructure.Enforcement;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="EnforcementRecord"/> to the <c>enforcement_records</c> table.
/// </summary>
internal sealed class EnforcementRecordConfiguration : IEntityTypeConfiguration<EnforcementRecord>
{
    /// <summary>
    /// Configures the enforcement mirror table.
    /// </summary>
    /// <param name="builder">Entity builder.</param>
    public void Configure(EntityTypeBuilder<EnforcementRecord> builder)
    {
        builder.ToTable("enforcement_records");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.Level).HasMaxLength(32);
        builder.Property(r => r.Reason).HasMaxLength(2000);
        builder.Property(r => r.SetBy).HasMaxLength(200);
        builder.HasIndex(r => new { r.AgentId, r.SetAt });
    }
}
