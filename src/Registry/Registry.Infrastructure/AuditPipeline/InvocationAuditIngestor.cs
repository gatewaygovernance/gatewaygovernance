using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Audit;
using Platform.Audit.Transports;
using Registry.Infrastructure.Persistence;
using StackExchange.Redis;

namespace Registry.Infrastructure.AuditPipeline;

/// <summary>
/// Development stand-in for the Event Hubs → ADX ingestion: reads gateway audit events from a Redis stream (consumer
/// group, acknowledged after commit) into the append-only <c>invocation_audit</c> table. Re-delivered events are ignored
/// by event id. Never enabled in production, where ADX ingests directly.
/// </summary>
/// <param name="scopes">Scope factory (database).</param>
/// <param name="options">Pipeline options.</param>
/// <param name="logger">Logger.</param>
public sealed class InvocationAuditIngestor(IServiceScopeFactory scopes, IOptions<AuditPipelineOptions> options, ILogger<InvocationAuditIngestor> logger) : BackgroundService
{
    /// <summary>
    /// Stores events not already stored.
    /// </summary>
    /// <param name="db">Database context.</param>
    /// <param name="events">Events.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Number of new events stored.</returns>
    public static async Task<int> StoreAsync(RegistryDbContext db, IReadOnlyList<AuditEvent> events, CancellationToken cancellationToken)
    {
        var ids = events.Select(e => e.EventId).ToList();
        var existing = await db.InvocationAudit.AsNoTracking().Where(r => ids.Contains(r.EventId)).Select(r => r.EventId).ToListAsync(cancellationToken);
        var fresh = events.Where(e => !existing.Contains(e.EventId)).DistinctBy(e => e.EventId).Select(InvocationAuditRecord.From).ToList();
        db.InvocationAudit.AddRange(fresh);
        await db.SaveChangesAsync(cancellationToken);
        await MarkSeenAsync(db, events, cancellationToken);
        return fresh.Count;
    }

    /// <summary>
    /// Feeds identity last-seen times from the events (ADR-0012 decision 2), so unused identities show up. It runs after
    /// the events are stored and a conflicting edit only skips this batch's update, which the next batch repeats.
    /// </summary>
    private static async Task MarkSeenAsync(RegistryDbContext db, IReadOnlyList<AuditEvent> events, CancellationToken cancellationToken)
    {
        var seen = events.Where(e => !string.IsNullOrEmpty(e.AgentPrincipal))
            .GroupBy(e => e.AgentPrincipal!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Max(e => e.Timestamp), StringComparer.Ordinal);
        if (seen.Count == 0) return;

        var owners = await db.Agents.OwnersByPrincipalAsync(seen.Keys, cancellationToken);
        var changed = false;
        foreach (var (principal, agent) in owners) changed |= agent.MarkSeen(principal, seen[principal]);

        if (!changed) return;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Best effort: a conflicting or refused edit skips this batch's update, which the next batch repeats.
            db.ChangeTracker.Clear();
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value.Ingest;
        if (!settings.Enabled) return;

        await using var redis = await Platform.Connections.RedisConnections.ConnectAsync(settings.RedisConnectionString!);
        var database = redis.GetDatabase();
        try
        {
            await database.StreamCreateConsumerGroupAsync(settings.Stream, settings.ConsumerGroup, StreamPosition.Beginning, createStream: true);
        }
        catch (RedisServerException ex) when (ex.Message.Contains("BUSYGROUP", StringComparison.Ordinal))
        {
            // The group already exists.
        }

        var consumer = Environment.MachineName;
        var position = "0";
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var entries = await database.StreamReadGroupAsync(settings.Stream, settings.ConsumerGroup, consumer, position, count: 200);
                if (entries.Length == 0)
                {
                    if (position == "0") position = ">";
                    else await Task.Delay(500, stoppingToken);
                    continue;
                }

                await using (var scope = scopes.CreateAsyncScope())
                {
                    var dead = await IngestAsync(scope.ServiceProvider.GetRequiredService<RegistryDbContext>(), entries, stoppingToken);
                    foreach (var (entry, reason) in dead)
                    {
                        await database.StreamAddAsync(settings.DeadLetterStreamName, [new("event", entry["event"]), new("source-id", entry.Id), new("reason", reason)]);
                        logger.LogWarning("Audit event {EntryId} was dead-lettered: {Reason}", entry.Id, reason);
                    }
                }

                await database.StreamAcknowledgeAsync(settings.Stream, settings.ConsumerGroup, entries.Select(e => e.Id).ToArray());
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Audit ingestion failed; retrying.");
                position = "0";
                await Task.Delay(2000, stoppingToken);
            }
        }
    }

    /// <summary>
    /// Stores the events of a batch read from the stream and returns the entries to dead-letter: those that cannot be
    /// read, and those the database refuses for their content (one at a time once the batch as a whole is refused).
    /// Every other entry is stored, so one bad event never stalls the stream. A failure that is not an entry's fault
    /// (the database is unreachable) is thrown, and the batch is read again.
    /// </summary>
    /// <param name="db">Database context.</param>
    /// <param name="entries">Stream entries.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entries to dead-letter, with the reason.</returns>
    public static async Task<IReadOnlyList<(StreamEntry Entry, string Reason)>> IngestAsync(RegistryDbContext db, IReadOnlyList<StreamEntry> entries, CancellationToken cancellationToken)
    {
        var dead = new List<(StreamEntry Entry, string Reason)>();
        var readable = new List<(StreamEntry Entry, AuditEvent Event)>();
        foreach (var entry in entries)
        {
            if (TryRead(entry) is { } auditEvent) readable.Add((entry, auditEvent));
            else dead.Add((entry, "unreadable event"));
        }

        try
        {
            await StoreAsync(db, [.. readable.Select(r => r.Event)], cancellationToken);
        }
        catch (DbUpdateException) when (readable.Count > 0)
        {
            db.ChangeTracker.Clear();
            foreach (var (entry, auditEvent) in readable)
            {
                try
                {
                    await StoreAsync(db, [auditEvent], cancellationToken);
                }
                catch (DbUpdateException ex) when (IsContentError(ex))
                {
                    db.ChangeTracker.Clear();
                    dead.Add((entry, ex.InnerException?.Message ?? ex.Message));
                }
            }
        }

        return dead;
    }

    /// <summary>
    /// Reads the event of a stream entry, or <c>null</c> when it is missing or malformed.
    /// </summary>
    private static AuditEvent? TryRead(StreamEntry entry)
    {
        try
        {
            return entry["event"] is { HasValue: true } payload ? JsonSerializer.Deserialize<AuditEvent>(payload.ToString(), AuditJson.Options) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Returns whether the database refused a save for the data itself (PostgreSQL classes 22 data exception and 23
    /// integrity violation) rather than for being unavailable.
    /// </summary>
    private static bool IsContentError(DbUpdateException exception) =>
        exception.InnerException is Npgsql.PostgresException postgres
        && (postgres.SqlState.StartsWith("22", StringComparison.Ordinal) || postgres.SqlState.StartsWith("23", StringComparison.Ordinal));
}
