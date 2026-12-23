using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Registry.Domain.People;
using Registry.Domain.Personas;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Persistence mapping for personas (ADR-0012): keyed by persona id, assurance levels as nullable columns.
/// </summary>
internal sealed class PersonaConfiguration : IEntityTypeConfiguration<Persona>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<Persona> builder)
    {
        builder.ToTable("personas");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).HasMaxLength(64).ValueGeneratedNever();
        builder.Property(p => p.Name).HasMaxLength(200);
        builder.Property(p => p.Audience).HasConversion<string>().HasMaxLength(16);
        builder.Property(p => p.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(p => p.IdentityProvider).HasMaxLength(100);
        builder.OwnsOne(p => p.Assurance, assurance =>
        {
            assurance.Property(a => a.Ial).HasColumnName("assurance_ial");
            assurance.Property(a => a.Aal).HasColumnName("assurance_aal");
            assurance.Property(a => a.Fal).HasColumnName("assurance_fal");
        });
        builder.HasOne<Person>().WithMany().HasForeignKey(p => p.OwnerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasXminConcurrencyToken();
    }
}
