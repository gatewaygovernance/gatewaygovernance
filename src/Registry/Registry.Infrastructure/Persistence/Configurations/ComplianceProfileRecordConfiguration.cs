using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Registry.Infrastructure.Compliance;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="ComplianceProfileRecord"/> to the <c>compliance_profiles</c> table.
/// </summary>
internal sealed class ComplianceProfileRecordConfiguration : IEntityTypeConfiguration<ComplianceProfileRecord>
{
    /// <summary>
    /// Configures the compliance profile table.
    /// </summary>
    /// <param name="builder">Entity builder.</param>
    public void Configure(EntityTypeBuilder<ComplianceProfileRecord> builder)
    {
        builder.ToTable("compliance_profiles");
        builder.HasKey(p => p.ProfileId);
        builder.Property(p => p.ProfileId).HasMaxLength(100).ValueGeneratedNever();
        builder.Property(p => p.Name).HasMaxLength(200);
        builder.Property(p => p.ContentHash).HasMaxLength(64).IsFixedLength();
        builder.Property(p => p.Content).HasColumnType("text");
    }
}
