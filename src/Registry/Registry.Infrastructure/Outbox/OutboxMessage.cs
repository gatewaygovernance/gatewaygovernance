using Platform.Messaging;
using Registry.Domain.Common;
using Registry.Infrastructure.Serialization;

namespace Registry.Infrastructure.Outbox;

/// <summary>
/// An integration event written in the same transaction as the change that produced it (transactional outbox).
/// <see cref="OutboxDispatcher"/> publishes undispatched messages and stamps <see cref="DispatchedAt"/>.
/// </summary>
public sealed class OutboxMessage
{
    /// <summary>Required by EF Core for materialization.</summary>
    private OutboxMessage()
    {
    }

    /// <summary>Primary key; also the message id used for idempotent delivery.</summary>
    public Guid Id { get; private set; }

    /// <summary>Integration topic.</summary>
    public string Topic { get; private set; } = string.Empty;

    /// <summary>Event type name, e.g. <c>AgentStateChanged</c>.</summary>
    public string Type { get; private set; } = string.Empty;

    /// <summary>JSON payload.</summary>
    public string Payload { get; private set; } = string.Empty;

    /// <summary>Time the event occurred.</summary>
    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>Time the event was published, or <c>null</c> while pending.</summary>
    public DateTimeOffset? DispatchedAt { get; private set; }

    /// <summary>Number of failed publish attempts.</summary>
    public int Attempts { get; private set; }

    /// <summary>
    /// Creates a pending message for a domain event.
    /// </summary>
    /// <param name="domainEvent">Event to publish.</param>
    /// <param name="topic">Integration topic.</param>
    /// <returns>The pending message.</returns>
    public static OutboxMessage For(IDomainEvent domainEvent, string topic) => new()
    {
        Id = Guid.NewGuid(),
        Topic = topic,
        Type = domainEvent.GetType().Name,
        Payload = RegistryJson.Serialize(domainEvent),
        OccurredAt = domainEvent.OccurredAt,
    };

    /// <summary>
    /// Converts the message to a transport envelope.
    /// </summary>
    /// <returns>The integration event.</returns>
    public IntegrationEvent ToIntegrationEvent() => new(Id, Topic, Type, OccurredAt, Payload);

    /// <summary>
    /// Marks the message as published.
    /// </summary>
    /// <param name="now">Publish time.</param>
    public void MarkDispatched(DateTimeOffset now) => DispatchedAt = now;

    /// <summary>
    /// Records a failed publish attempt.
    /// </summary>
    public void MarkFailed() => Attempts++;
}
