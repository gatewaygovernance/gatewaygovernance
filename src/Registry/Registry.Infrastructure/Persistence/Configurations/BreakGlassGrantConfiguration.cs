using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Registry.Domain.Agents;
using Registry.Domain.BreakGlass;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="BreakGlassGrant"/> to the <c>break_glass_grants</c> table.
/// </summary>
internal sealed class BreakGlassGrantConfiguration : IEntityTypeConfiguration<BreakGlassGrant>
{
    /// <summary>
    /// Configures the break-glass table.
    /// </summary>
    /// <param name="builder">Entity builder.</param>
    public void Configure(EntityTypeBuilder<BreakGlassGrant> builder)
    {
        builder.ToTable("break_glass_grants");
        builder.HasKey(g => g.Id);
        builder.Property(g => g.Id).ValueGeneratedNever();
        builder.Property(g => g.Status).HasConversion<string>().HasMaxLength(32);
        builder.Property(g => g.Reason).HasMaxLength(2000);
        builder.Property(g => g.RequestedBy).HasMaxLength(200);
        builder.Property(g => g.ReviewedBy).HasMaxLength(200);
        builder.HasOne<Agent>().WithMany().HasForeignKey(g => g.AgentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(g => new { g.AgentId, g.Status });
        builder.OwnsMany(g => g.Grants, grants =>
        {
            grants.ToJson();
            grants.Property(c => c.Kind).HasConversion<string>();
        });
        builder.Ignore(g => g.DomainEvents);
        builder.HasXminConcurrencyToken();
    }
}
