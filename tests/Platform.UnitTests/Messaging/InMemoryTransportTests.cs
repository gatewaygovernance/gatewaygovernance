using Platform.Messaging;
using Platform.Messaging.Transports;

namespace Platform.UnitTests.Messaging;

/// <summary>
/// Subscription semantics of the in-memory transport used by unit tests.
/// </summary>
public sealed class InMemoryTransportTests
{
    /// <summary>Each subscription receives every event published after it subscribed.</summary>
    [Fact]
    public async Task Publish_DeliversToEverySubscription()
    {
        var transport = new InMemoryTransport();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var gatewayReceived = new TaskCompletionSource<IntegrationEvent>();
        var llmGatewayReceived = new TaskCompletionSource<IntegrationEvent>();

        _ = transport.SubscribeAsync(IntegrationTopics.ContractChanged, "mcp-gateway", (e, _) => Complete(gatewayReceived, e), cts.Token);
        _ = transport.SubscribeAsync(IntegrationTopics.ContractChanged, "llm-gateway", (e, _) => Complete(llmGatewayReceived, e), cts.Token);
        await Task.Delay(50, cts.Token);

        var published = new IntegrationEvent(Guid.NewGuid(), IntegrationTopics.ContractChanged, "ContractChanged", DateTimeOffset.UtcNow, "{}");
        await transport.PublishAsync(published, cts.Token);

        Assert.Equal(published.Id, (await gatewayReceived.Task.WaitAsync(cts.Token)).Id);
        Assert.Equal(published.Id, (await llmGatewayReceived.Task.WaitAsync(cts.Token)).Id);
    }

    /// <summary>
    /// Completes a task source from a handler.
    /// </summary>
    private static Task Complete(TaskCompletionSource<IntegrationEvent> source, IntegrationEvent integrationEvent)
    {
        source.TrySetResult(integrationEvent);
        return Task.CompletedTask;
    }
}
