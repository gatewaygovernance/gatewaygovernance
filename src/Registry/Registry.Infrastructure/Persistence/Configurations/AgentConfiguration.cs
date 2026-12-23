using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Registry.Domain.Agents;
using Registry.Domain.People;
using Registry.Domain.Themes;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="Agent"/> to the <c>agents</c> table. Environments, models and connectors are stored as JSONB
/// columns; sensitive data categories as a <c>text[]</c> column.
/// </summary>
internal sealed class AgentConfiguration : IEntityTypeConfiguration<Agent>
{
    /// <summary>
    /// Configures the agent table, its foreign keys and owned JSON collections.
    /// </summary>
    /// <param name="builder">Entity builder.</param>
    public void Configure(EntityTypeBuilder<Agent> builder)
    {
        builder.ToTable("agents");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.ExternalKey).HasMaxLength(200);
        builder.HasIndex(a => a.ExternalKey).IsUnique();
        builder.Property(a => a.Name).HasMaxLength(200);
        builder.Property(a => a.RegistrationCommit).HasMaxLength(64);
        builder.Property(a => a.Purpose).HasMaxLength(2000);
        builder.Property(a => a.Audience).HasMaxLength(16);
        builder.Property(a => a.CreatedBy).HasMaxLength(200);
        builder.Property(a => a.RetirementReason).HasMaxLength(2000);
        builder.HasIndex(a => a.RecertificationDueAt);
        builder.Property(a => a.Class).HasConversion<string>().HasMaxLength(32);
        builder.Property(a => a.CreatedVia).HasConversion<string>().HasMaxLength(32);
        builder.Property(a => a.LifecycleState).HasConversion<string>().HasMaxLength(32);
        builder.HasIndex(a => a.LifecycleState);
        builder.HasIndex(a => a.SponsorId);
        builder.HasIndex(a => a.BusinessThemeId);

        builder.HasOne<Person>().WithMany().HasForeignKey(a => a.SponsorId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Person>().WithMany().HasForeignKey(a => a.OperatorId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Person>().WithMany().HasForeignKey(a => a.ReviewerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<BusinessTheme>().WithMany().HasForeignKey(a => a.BusinessThemeId).OnDelete(DeleteBehavior.Restrict);

        builder.OwnsMany(a => a.Environments, env =>
        {
            env.ToJson();
            env.Property(e => e.EnvironmentType).HasConversion<string>();
            env.Property(e => e.CredentialKind).HasConversion<string>();
            env.Property(e => e.State).HasConversion<string>();
        });
        builder.OwnsMany(a => a.ModelsUsed, models => models.ToJson());
        builder.OwnsMany(a => a.Escalation, routes => routes.ToJson());
        builder.OwnsOne(a => a.Runtime, runtime => runtime.ToJson());
        builder.OwnsMany(a => a.Connectors, connectors => connectors.ToJson());

        builder.Ignore(a => a.DomainEvents);
        builder.HasXminConcurrencyToken();
    }
}
