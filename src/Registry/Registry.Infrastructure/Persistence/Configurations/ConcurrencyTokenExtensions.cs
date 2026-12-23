using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Shared configuration for optimistic concurrency on aggregates that several people may edit at once
/// (e.g. two approvers approving the same assessment).
/// </summary>
internal static class ConcurrencyTokenExtensions
{
    /// <summary>
    /// Maps PostgreSQL's <c>xmin</c> system column as a row-version concurrency token, so a conflicting save fails
    /// with a concurrency exception instead of silently overwriting the other change.
    /// </summary>
    /// <typeparam name="TEntity">Entity type.</typeparam>
    /// <param name="builder">Entity builder.</param>
    public static void HasXminConcurrencyToken<TEntity>(this EntityTypeBuilder<TEntity> builder)
        where TEntity : class =>
        builder.Property<uint>("RowVersion").HasColumnName("xmin").HasColumnType("xid").IsRowVersion();
}
