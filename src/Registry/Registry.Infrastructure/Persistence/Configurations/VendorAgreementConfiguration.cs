using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Registry.Domain.Vendors;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="VendorAgreement"/> to the <c>vendor_agreements</c> table, unique per vendor, type and effective date.
/// </summary>
internal sealed class VendorAgreementConfiguration : IEntityTypeConfiguration<VendorAgreement>
{
    /// <summary>
    /// Configures the agreement table.
    /// </summary>
    /// <param name="builder">Entity builder.</param>
    public void Configure(EntityTypeBuilder<VendorAgreement> builder)
    {
        builder.ToTable("vendor_agreements");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.AgreementType).HasMaxLength(100);
        builder.Property(a => a.Status).HasConversion<string>().HasMaxLength(32);
        builder.Property(a => a.DocumentReference).HasMaxLength(500);
        builder.HasIndex(a => new { a.VendorId, a.AgreementType, a.EffectiveDate }).IsUnique();
        builder.HasIndex(a => a.ExpiryDate);
    }
}
