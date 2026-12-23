using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Registry.Domain.Vendors;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="Vendor"/> to the <c>vendors</c> table. Agreements are always loaded with their vendor.
/// </summary>
internal sealed class VendorConfiguration : IEntityTypeConfiguration<Vendor>
{
    /// <summary>
    /// Configures the vendor table and its agreements relationship.
    /// </summary>
    /// <param name="builder">Entity builder.</param>
    public void Configure(EntityTypeBuilder<Vendor> builder)
    {
        builder.ToTable("vendors");
        builder.HasKey(v => v.Id);
        builder.Property(v => v.Id).ValueGeneratedNever();
        builder.Property(v => v.Name).HasMaxLength(200);
        builder.HasIndex(v => v.Name).IsUnique();
        builder.HasMany(v => v.Agreements).WithOne().HasForeignKey(a => a.VendorId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(v => v.Agreements).AutoInclude();
        builder.HasXminConcurrencyToken();
    }
}
