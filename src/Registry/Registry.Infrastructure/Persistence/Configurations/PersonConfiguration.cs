using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Registry.Domain.People;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="Person"/> to the <c>persons</c> table with a unique email.
/// </summary>
internal sealed class PersonConfiguration : IEntityTypeConfiguration<Person>
{
    /// <summary>
    /// Configures the person table.
    /// </summary>
    /// <param name="builder">Entity builder.</param>
    public void Configure(EntityTypeBuilder<Person> builder)
    {
        builder.ToTable("persons");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.DisplayName).HasMaxLength(200);
        builder.Property(p => p.Email).HasMaxLength(320);
        builder.HasIndex(p => p.Email).IsUnique();
        builder.Property(p => p.IdentityProviderId).HasMaxLength(100);
        builder.Property(p => p.IdentityProviderSubject).HasMaxLength(200);
    }
}
