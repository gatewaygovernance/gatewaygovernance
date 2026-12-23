using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Platform.Messaging.Transports;

/// <summary>
/// Single-process transport for unit tests: one channel per topic/subscription pair. Not durable; never use in a
/// deployed environment.
/// </summary>
public sealed class InMemoryTransport : IIntegrationEventTransport
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, Channel<IntegrationEvent>>> _topics = new();

    /// <inheritdoc />
    public async Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        foreach (var channel in SubscriptionsOf(integrationEvent.Topic).Values)
        {
            await channel.Writer.WriteAsync(integrationEvent, cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task SubscribeAsync(
        string topic,
        string subscription,
        Func<IntegrationEvent, CancellationToken, Task> handler,
        CancellationToken cancellationToken)
    {
        var channel = SubscriptionsOf(topic).GetOrAdd(subscription, _ => Channel.CreateUnbounded<IntegrationEvent>());
        try
        {
            await foreach (var integrationEvent in channel.Reader.ReadAllAsync(cancellationToken))
            {
                await handler(integrationEvent, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Returns the subscription channels of a topic, creating the topic entry on first use.
    /// </summary>
    private ConcurrentDictionary<string, Channel<IntegrationEvent>> SubscriptionsOf(string topic) =>
        _topics.GetOrAdd(topic, _ => new ConcurrentDictionary<string, Channel<IntegrationEvent>>());
}
