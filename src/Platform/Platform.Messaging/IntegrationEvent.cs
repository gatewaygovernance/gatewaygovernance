namespace Platform.Messaging;

/// <summary>
/// Transport-neutral envelope for an event published between services (e.g. registry to gateways).
/// </summary>
/// <param name="Id">Unique message id, used by consumers for idempotency.</param>
/// <param name="Topic">Topic the event is published on (see <see cref="IntegrationTopics"/>).</param>
/// <param name="Type">Event type name, e.g. <c>ContractChanged</c>.</param>
/// <param name="OccurredAt">Time the underlying change happened.</param>
/// <param name="Payload">JSON payload.</param>
public sealed record IntegrationEvent(Guid Id, string Topic, string Type, DateTimeOffset OccurredAt, string Payload);
