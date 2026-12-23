using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Audit;
using Platform.Audit.Transports;
using Registry.Infrastructure.Persistence;
using AuditEvent = Platform.Audit.AuditEvent;
using TrailEntry = Registry.Infrastructure.Auditing.AuditEvent;

namespace Registry.Infrastructure.AuditPipeline;

/// <summary>
/// Exports the registry's chained audit trail into the shared audit pipeline (plan item 4.9, registry-audit-retention), so registry changes
/// get the same write-once retention as gateway decisions. It resumes from a watermark, exports in sequence order, and
/// holds an advisory lock so only one replica exports. Event ids derive from chain hashes, so a batch re-sent after a
/// crash carries the same ids and the store can deduplicate.
/// </summary>
/// <param name="scopes">Scope factory (database).</param>
/// <param name="transport">Export transport.</param>
/// <param name="options">Pipeline options.</param>
/// <param name="logger">Logger.</param>
public sealed class RegistryAuditExporter(
    IServiceScopeFactory scopes,
    [FromKeyedServices(RegistryAuditExporter.TransportName)] IEventTransport transport,
    IOptions<AuditPipelineOptions> options,
    ILogger<RegistryAuditExporter> logger) : BackgroundService
{
    /// <summary>Key of the export transport.</summary>
    public const string TransportName = "AuditPipeline:Export";

    private const long ExportLockKey = 7_311_002;

    /// <summary>
    /// Exports everything after the watermark (one batch per call).
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Number of events exported.</returns>
    public async Task<int> ExportBatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RegistryDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var locked = await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock({ExportLockKey}) AS \"Value\"").SingleAsync(cancellationToken);
        if (!locked) return 0;

        var watermark = await db.AuditExportWatermarks.SingleOrDefaultAsync(cancellationToken);
        if (watermark is null)
        {
            watermark = new AuditExportWatermark();
            db.AuditExportWatermarks.Add(watermark);
        }

        var rows = await db.AuditEvents.AsNoTracking()
            .Where(e => e.Sequence > watermark.LastSequence)
            .OrderBy(e => e.Sequence)
            .Take(options.Value.Export.BatchSize)
            .ToListAsync(cancellationToken);
        if (rows.Count == 0) return 0;

        await transport.SendAsync(rows.Select(ToEvent).ToList(), cancellationToken);
        watermark.Advance(rows[^1].Sequence);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return rows.Count;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.Export.Transport == EventTransportKind.None) return;

        using var timer = new PeriodicTimer(options.Value.ExportInterval);
        do
        {
            try
            {
                while (await ExportBatchAsync(stoppingToken) == options.Value.Export.BatchSize)
                {
                    // A full batch means more may be waiting.
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Registry audit export failed; it resumes from the watermark on the next tick.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// Maps a trail entry to a shared audit event.
    /// </summary>
    private static AuditEvent ToEvent(TrailEntry row) => new()
    {
        EventId = new Guid(Convert.FromHexString(row.Hash)[..16]),
        Timestamp = row.OccurredAt,
        Source = "registry",
        EventType = row.EntityType == Registry.Infrastructure.Auditing.AuditTrailWriter.LifecycleEntityType ? AuditEventTypes.IdentityLifecycle : AuditEventTypes.RegistryChange,
        Decision = AuditDecisions.Allow,
        Reason = row.Action,
        ActorId = row.ActorId,
        EntityType = row.EntityType,
        EntityId = row.EntityId,
        Before = row.Before,
        After = row.After,
        ChainSequence = row.Sequence,
        ChainHash = row.Hash,
    };
}
