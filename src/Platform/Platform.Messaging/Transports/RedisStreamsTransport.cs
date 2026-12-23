using StackExchange.Redis;

namespace Platform.Messaging.Transports;

/// <summary>
/// Redis Streams transport for local development and integration tests. Each topic is a stream; each subscription is a
/// consumer group, so replicas of one service compete for messages exactly as with Service Bus subscriptions.
/// Unacknowledged messages are re-read from the group's pending list on the next poll.
/// </summary>
/// <param name="connection">Redis connection.</param>
public sealed class RedisStreamsTransport(IConnectionMultiplexer connection) : IIntegrationEventTransport
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);
    private const int BatchSize = 50;
    private const int MaxStreamLength = 100_000;
    private static readonly TimeSpan ClaimIdleTime = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Redis key of a topic's stream.
    /// </summary>
    /// <param name="topic">Topic name.</param>
    /// <returns>The stream key.</returns>
    public static string StreamKey(string topic) => $"events:{topic}";

    /// <inheritdoc />
    public Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken) =>
        connection.GetDatabase().StreamAddAsync(
            StreamKey(integrationEvent.Topic),
            [
                new NameValueEntry("id", integrationEvent.Id.ToString()),
                new NameValueEntry("type", integrationEvent.Type),
                new NameValueEntry("occurredAt", integrationEvent.OccurredAt.ToString("O")),
                new NameValueEntry("payload", integrationEvent.Payload),
            ],
            maxLength: MaxStreamLength,
            useApproximateMaxLength: true);

    /// <inheritdoc />
    public async Task SubscribeAsync(
        string topic,
        string subscription,
        Func<IntegrationEvent, CancellationToken, Task> handler,
        CancellationToken cancellationToken)
    {
        var database = connection.GetDatabase();
        var stream = StreamKey(topic);
        var consumer = $"{Environment.MachineName}-{Guid.NewGuid():N}";
        await EnsureGroupAsync(database, stream, subscription);

        while (!cancellationToken.IsCancellationRequested)
        {
            var entries = await NextBatchAsync(database, stream, subscription, consumer);
            foreach (var entry in entries)
            {
                await handler(ToEvent(topic, entry), cancellationToken);
                await database.StreamAcknowledgeAsync(stream, subscription, entry.Id);
            }

            if (entries.Length == 0)
            {
                await Task.Delay(PollInterval, cancellationToken).ContinueWith(_ => { }, CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// Returns the next batch to process, in priority order: entries abandoned by crashed consumers (idle beyond
    /// <see cref="ClaimIdleTime"/>), this consumer's own unacknowledged entries, then new entries.
    /// </summary>
    private static async Task<StreamEntry[]> NextBatchAsync(IDatabase database, string stream, string group, string consumer)
    {
        var claimed = await database.StreamAutoClaimAsync(stream, group, consumer, (long)ClaimIdleTime.TotalMilliseconds, "0-0", BatchSize);
        if (claimed.ClaimedEntries.Length > 0) return claimed.ClaimedEntries;

        var pending = await database.StreamReadGroupAsync(stream, group, consumer, "0", BatchSize);
        return pending.Length > 0 ? pending : await database.StreamReadGroupAsync(stream, group, consumer, ">", BatchSize);
    }

    /// <summary>
    /// Creates the consumer group (and stream) if missing, starting from the beginning of the stream.
    /// </summary>
    private static async Task EnsureGroupAsync(IDatabase database, string stream, string group)
    {
        try
        {
            await database.StreamCreateConsumerGroupAsync(stream, group, StreamPosition.Beginning, createStream: true);
        }
        catch (RedisServerException ex) when (ex.Message.Contains("BUSYGROUP", StringComparison.Ordinal))
        {
        }
    }

    /// <summary>
    /// Converts a stream entry back into an event envelope.
    /// </summary>
    private static IntegrationEvent ToEvent(string topic, StreamEntry entry) => new(
        Guid.Parse(entry["id"].ToString()),
        topic,
        entry["type"].ToString(),
        DateTimeOffset.Parse(entry["occurredAt"].ToString()),
        entry["payload"].ToString());
}
