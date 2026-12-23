using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Platform.Messaging;

namespace Gateway.IntegrationTests.Infrastructure;

/// <summary>
/// Subscribes to a topic on the gateway's messaging transport and collects events, so tests can assert on alerts and
/// enforcement changes, or publish registry events into the gateway.
/// </summary>
public sealed class EventProbe : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();

    /// <summary>
    /// Starts collecting events from a topic.
    /// </summary>
    /// <param name="services">Gateway service provider.</param>
    /// <param name="topic">Topic.</param>
    public EventProbe(IServiceProvider services, string topic)
    {
        Transport = services.GetRequiredService<IIntegrationEventTransport>();
        _ = Transport.SubscribeAsync(topic, $"probe-{Guid.NewGuid():N}", (e, _) =>
        {
            Events.Enqueue(e);
            return Task.CompletedTask;
        }, _stop.Token);
    }

    /// <summary>The gateway's transport.</summary>
    public IIntegrationEventTransport Transport { get; }

    /// <summary>Collected events.</summary>
    public ConcurrentQueue<IntegrationEvent> Events { get; } = new();

    /// <summary>
    /// Waits until a condition holds or the timeout elapses.
    /// </summary>
    /// <param name="condition">Condition.</param>
    /// <param name="timeout">Timeout (default 5 s).</param>
    /// <returns><c>true</c> when the condition became true.</returns>
    public static async Task<bool> EventuallyAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(25);
        }

        return condition();
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _stop.Dispose();
        return ValueTask.CompletedTask;
    }
}
