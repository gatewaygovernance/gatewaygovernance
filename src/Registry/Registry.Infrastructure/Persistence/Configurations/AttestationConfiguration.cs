using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Registry.Domain.Agents;
using Registry.Domain.Attestations;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="Attestation"/> to the <c>attestations</c> table.
/// </summary>
internal sealed class AttestationConfiguration : IEntityTypeConfiguration<Attestation>
{
    /// <summary>
    /// Configures the attestation table.
    /// </summary>
    /// <param name="builder">Entity builder.</param>
    public void Configure(EntityTypeBuilder<Attestation> builder)
    {
        builder.ToTable("attestations");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.Method).HasMaxLength(100);
        builder.Property(a => a.Subject).HasMaxLength(200);
        builder.Property(a => a.AttesterId).HasMaxLength(200);
        builder.Property(a => a.EvidenceReference).HasMaxLength(500);
        builder.HasOne<Agent>().WithMany().HasForeignKey(a => a.AgentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(a => new { a.AgentId, a.ExpiresAt });
    }
}
