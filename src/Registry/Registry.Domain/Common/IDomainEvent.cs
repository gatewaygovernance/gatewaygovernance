namespace Registry.Domain.Common;

/// <summary>
/// A fact raised by an aggregate. Domain events are written to the transactional outbox and published to gateways.
/// </summary>
public interface IDomainEvent
{
    /// <summary>
    /// Time the change happened.
    /// </summary>
    DateTimeOffset OccurredAt { get; }
}
