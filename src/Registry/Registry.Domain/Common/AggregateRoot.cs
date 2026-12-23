namespace Registry.Domain.Common;

/// <summary>
/// Base class for aggregates that raise domain events. Events accumulate until the persistence layer writes them to
/// the outbox in the same transaction as the change.
/// </summary>
public abstract class AggregateRoot
{
    private readonly List<IDomainEvent> _domainEvents = [];

    /// <summary>
    /// Events raised since the aggregate was loaded or last saved.
    /// </summary>
    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents;

    /// <summary>
    /// Clears events once they have been written to the outbox.
    /// </summary>
    public void ClearDomainEvents() => _domainEvents.Clear();

    /// <summary>
    /// Records an event.
    /// </summary>
    /// <param name="domainEvent">The event.</param>
    protected void Raise(IDomainEvent domainEvent) => _domainEvents.Add(domainEvent);
}
