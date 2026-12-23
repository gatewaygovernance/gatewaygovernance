using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Registry.Infrastructure.Outbox;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="OutboxMessage"/> to the <c>outbox_messages</c> table with a partial index over pending messages.
/// </summary>
internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    /// <summary>
    /// Configures the outbox table.
    /// </summary>
    /// <param name="builder">Entity builder.</param>
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("outbox_messages");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.Topic).HasMaxLength(100);
        builder.Property(m => m.Type).HasMaxLength(100);
        builder.Property(m => m.Payload).HasColumnType("jsonb");
        builder.HasIndex(m => m.OccurredAt).HasFilter("\"DispatchedAt\" IS NULL");
    }
}
