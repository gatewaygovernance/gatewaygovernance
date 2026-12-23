using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Messaging;
using Registry.Infrastructure.Persistence;

namespace Registry.Infrastructure.Outbox;

/// <summary>
/// Publishes outbox messages in occurrence order. Rows are claimed with <c>FOR UPDATE SKIP LOCKED</c> so several
/// registry replicas can dispatch concurrently without double-publishing; consumers still de-duplicate by message id.
/// Target latency from commit to publish is well under the 60-second propagation budget (RG-N02).
/// </summary>
/// <param name="configuration">Configuration; <c>Registry:DispatchOutbox=false</c> disables dispatch on this instance.</param>
/// <param name="scopes">Scope factory (one DbContext per batch).</param>
/// <param name="clock">Time source.</param>
/// <param name="logger">Logger.</param>
public sealed class OutboxDispatcher(
    IConfiguration configuration,
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    /// <summary>Delay between polls when the outbox is empty.</summary>
    public static readonly TimeSpan IdleDelay = TimeSpan.FromMilliseconds(500);

    private const int BatchSize = 100;

    /// <summary>
    /// Polls and dispatches until shutdown.
    /// </summary>
    /// <param name="stoppingToken">Signals host shutdown.</param>
    /// <returns>A task that completes on shutdown.</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Registry:DispatchOutbox", true))
        {
            logger.LogInformation("Outbox dispatch is disabled on this instance.");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            int dispatched;
            try
            {
                dispatched = await DispatchBatchAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Outbox dispatch failed; retrying.");
                dispatched = 0;
            }

            if (dispatched == 0)
            {
                await Task.Delay(IdleDelay, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// Claims and publishes one batch. Publishing stops at the first failure so ordering is preserved.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Number of messages published.</returns>
    public async Task<int> DispatchBatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RegistryDbContext>();
        var transport = scope.ServiceProvider.GetRequiredService<IIntegrationEventTransport>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var batch = await db.OutboxMessages
            .FromSql($"SELECT * FROM outbox_messages WHERE \"DispatchedAt\" IS NULL ORDER BY \"OccurredAt\" LIMIT {BatchSize} FOR UPDATE SKIP LOCKED")
            .ToListAsync(cancellationToken);

        var published = 0;
        foreach (var message in batch)
        {
            try
            {
                await transport.PublishAsync(message.ToIntegrationEvent(), cancellationToken);
                message.MarkDispatched(clock.GetUtcNow());
                published++;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                message.MarkFailed();
                logger.LogWarning(ex, "Publishing outbox message {MessageId} to {Topic} failed.", message.Id, message.Topic);
                break;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return published;
    }
}
