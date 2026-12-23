using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Registry.Domain.Themes;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="BusinessTheme"/> to the <c>business_themes</c> table with a self-referencing parent.
/// </summary>
internal sealed class BusinessThemeConfiguration : IEntityTypeConfiguration<BusinessTheme>
{
    /// <summary>
    /// Configures the theme table.
    /// </summary>
    /// <param name="builder">Entity builder.</param>
    public void Configure(EntityTypeBuilder<BusinessTheme> builder)
    {
        builder.ToTable("business_themes");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.Name).HasMaxLength(200);
        builder.HasIndex(t => t.Name).IsUnique();
        builder.Property(t => t.Description).HasMaxLength(2000);
        builder.HasOne<BusinessTheme>().WithMany().HasForeignKey(t => t.ParentThemeId).OnDelete(DeleteBehavior.Restrict);
    }
}
