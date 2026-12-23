namespace Platform.Messaging;

/// <summary>
/// Handles events from one topic. Register implementations with
/// <see cref="MessagingServiceCollectionExtensions.AddIntegrationEventHandler{THandler}"/>.
/// </summary>
public interface IIntegrationEventHandler
{
    /// <summary>
    /// Topic this handler consumes.
    /// </summary>
    string Topic { get; }

    /// <summary>
    /// Processes one event. Implementations must be idempotent because delivery is at-least-once.
    /// </summary>
    /// <param name="integrationEvent">The event.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task completing when the event has been processed.</returns>
    Task HandleAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken);
}
