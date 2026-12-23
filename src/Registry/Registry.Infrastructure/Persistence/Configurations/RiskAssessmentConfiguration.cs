using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Registry.Domain.Agents;
using Registry.Domain.Risk;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="RiskAssessment"/> to the <c>risk_assessments</c> table with approvals stored as JSONB.
/// </summary>
internal sealed class RiskAssessmentConfiguration : IEntityTypeConfiguration<RiskAssessment>
{
    /// <summary>
    /// Configures the risk assessment table.
    /// </summary>
    /// <param name="builder">Entity builder.</param>
    public void Configure(EntityTypeBuilder<RiskAssessment> builder)
    {
        builder.ToTable("risk_assessments");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.AssessorId).HasMaxLength(200);
        builder.Property(r => r.EvidenceReference).HasMaxLength(500);
        builder.HasOne<Agent>().WithMany().HasForeignKey(r => r.AgentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(r => new { r.AgentId, r.AssessedAt });
        builder.OwnsMany(r => r.Approvals, approvals => approvals.ToJson());
        builder.OwnsOne(r => r.Axes, axes => axes.ToJson());
        builder.OwnsOne(r => r.Declaration, declaration => declaration.ToJson());
        builder.Property(r => r.SecurityConfirmedBy).HasMaxLength(200);
        builder.HasXminConcurrencyToken();
    }
}
