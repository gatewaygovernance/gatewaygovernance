using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Registry.Domain.Agents;
using Registry.Domain.Contracts;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="AccessContract"/> to the <c>access_contracts</c> table. A check constraint enforces separation of
/// duties at the database level; immutability triggers are added by migration.
/// </summary>
internal sealed class AccessContractConfiguration : IEntityTypeConfiguration<AccessContract>
{
    /// <summary>
    /// SoD in SQL: submitter, reviewer and approver are pairwise distinct whenever set.
    /// </summary>
    private const string SeparationOfDutiesCheck =
        "(\"ReviewedBy\" IS NULL OR \"ReviewedBy\" <> \"SubmittedBy\") AND " +
        "(\"ApprovedBy\" IS NULL OR (\"ApprovedBy\" <> \"SubmittedBy\" AND \"ApprovedBy\" <> \"ReviewedBy\"))";

    /// <summary>
    /// Configures the contract table.
    /// </summary>
    /// <param name="builder">Entity builder.</param>
    public void Configure(EntityTypeBuilder<AccessContract> builder)
    {
        builder.ToTable("access_contracts", table => table.HasCheckConstraint("CK_access_contracts_separation_of_duties", SeparationOfDutiesCheck));
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.HasIndex(c => new { c.AgentId, c.Version }).IsUnique();
        builder.Property(c => c.Status).HasConversion<string>().HasMaxLength(32);
        builder.Property(c => c.SubmittedBy).HasMaxLength(200);
        builder.Property(c => c.ReviewedBy).HasMaxLength(200);
        builder.Property(c => c.ApprovedBy).HasMaxLength(200);
        builder.HasOne<Agent>().WithMany().HasForeignKey(c => c.AgentId).OnDelete(DeleteBehavior.Restrict);

        builder.OwnsMany(c => c.Grants, grants =>
        {
            grants.ToJson();
            grants.Property(g => g.Kind).HasConversion<string>();
        });
        builder.OwnsMany(c => c.History, history => history.ToJson());
        builder.OwnsMany(c => c.Budgets, budgets => budgets.ToJson());
        builder.OwnsMany(c => c.HandoffRoutes, routes => routes.ToJson());

        builder.Ignore(c => c.DomainEvents);
        builder.HasXminConcurrencyToken();
    }
}
