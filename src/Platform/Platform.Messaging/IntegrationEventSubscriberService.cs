using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Platform.Messaging;

/// <summary>
/// Background service that runs one subscription loop per registered <see cref="IIntegrationEventHandler"/>.
/// A loop that faults is restarted after a short delay so a transient broker outage does not stop consumption.
/// </summary>
/// <param name="transport">Message transport.</param>
/// <param name="handlers">Registered handlers.</param>
/// <param name="options">Messaging options (subscription name).</param>
/// <param name="logger">Logger.</param>
public sealed class IntegrationEventSubscriberService(
    IIntegrationEventTransport transport,
    IEnumerable<IIntegrationEventHandler> handlers,
    IOptions<MessagingOptions> options,
    ILogger<IntegrationEventSubscriberService> logger) : BackgroundService
{
    private static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Starts all subscription loops and waits for shutdown.
    /// </summary>
    /// <param name="stoppingToken">Signals host shutdown.</param>
    /// <returns>A task that completes on shutdown.</returns>
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(handlers.Select(handler => RunAsync(handler, stoppingToken)));

    /// <summary>
    /// Runs one handler's subscription, restarting it after failures until shutdown.
    /// </summary>
    private async Task RunAsync(IIntegrationEventHandler handler, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await transport.SubscribeAsync(handler.Topic, options.Value.SubscriptionName, handler.HandleAsync, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Subscription to {Topic} failed; restarting.", handler.Topic);
                await Task.Delay(RestartDelay, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
            }
        }
    }
}
