using Registry.Domain.Common;
using Registry.Infrastructure.Persistence;

namespace Registry.Infrastructure.Outbox;

/// <summary>
/// Moves pending domain events from tracked aggregates into the outbox before the transaction commits.
/// </summary>
internal static class OutboxWriter
{
    /// <summary>
    /// Adds an outbox message for every pending domain event of every tracked aggregate, then clears the events.
    /// </summary>
    /// <param name="db">Context whose tracked aggregates are scanned.</param>
    public static void Collect(RegistryDbContext db)
    {
        foreach (var aggregate in db.ChangeTracker.Entries<AggregateRoot>().Select(e => e.Entity).Where(a => a.DomainEvents.Count > 0).ToList())
        {
            db.OutboxMessages.AddRange(aggregate.DomainEvents.Select(e => OutboxMessage.For(e, OutboxTopics.For(e))));
            aggregate.ClearDomainEvents();
        }
    }
}
