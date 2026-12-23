namespace Platform.Messaging;

/// <summary>
/// A message broker that can publish events to topics and deliver them to named subscriptions. Within one subscription,
/// replicas compete for messages (each message is handled once per subscription).
/// </summary>
public interface IIntegrationEventTransport
{
    /// <summary>
    /// Publishes an event to its topic.
    /// </summary>
    /// <param name="integrationEvent">Event to publish.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task completing when the broker has accepted the event.</returns>
    Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken);

    /// <summary>
    /// Receives events from a topic subscription until cancelled. A message is acknowledged only after
    /// <paramref name="handler"/> completes; a throwing handler causes redelivery (and eventually dead-lettering).
    /// </summary>
    /// <param name="topic">Topic to subscribe to.</param>
    /// <param name="subscription">Subscription name (one per consuming service).</param>
    /// <param name="handler">Callback for each event.</param>
    /// <param name="cancellationToken">Stops the subscription.</param>
    /// <returns>A task that runs until cancellation.</returns>
    Task SubscribeAsync(
        string topic,
        string subscription,
        Func<IntegrationEvent, CancellationToken, Task> handler,
        CancellationToken cancellationToken);
}
