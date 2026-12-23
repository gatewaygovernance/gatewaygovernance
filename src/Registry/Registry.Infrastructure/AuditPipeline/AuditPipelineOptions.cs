using Platform.Audit;

namespace Registry.Infrastructure.AuditPipeline;

/// <summary>
/// The registry's part of the audit pipeline (plan items 4.9–4.10), bound from <c>AuditPipeline</c>:
/// exporting its own chained trail to the shared pipeline, ingesting gateway events where no ADX exists (development),
/// and where invocation queries are answered.
/// </summary>
public sealed class AuditPipelineOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "AuditPipeline";

    /// <summary>Export of the registry trail; disabled when <see cref="EventSinkOptions.Transport"/> is <c>None</c>.</summary>
    public EventSinkOptions Export { get; set; } = new() { Transport = EventTransportKind.None };

    /// <summary>How often the exporter looks for new trail entries.</summary>
    public TimeSpan ExportInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Gateway event ingestion into PostgreSQL (development only; production ingests into ADX from Event Hubs).</summary>
    public IngestOptions Ingest { get; set; } = new();

    /// <summary>Where invocation queries run.</summary>
    public AuditQueryStore QueryStore { get; set; } = AuditQueryStore.Postgres;

    /// <summary>Azure Data Explorer settings for <see cref="AuditQueryStore.Adx"/>.</summary>
    public AdxOptions Adx { get; set; } = new();
}

/// <summary>
/// Development ingestion of gateway audit events from a Redis stream.
/// </summary>
public sealed class IngestOptions
{
    /// <summary>Whether ingestion runs.</summary>
    public bool Enabled { get; set; }

    /// <summary>Redis connection string.</summary>
    public string? RedisConnectionString { get; set; }

    /// <summary>Stream the gateways write to.</summary>
    public string Stream { get; set; } = "audit:events";

    /// <summary>Consumer group (one per registry deployment).</summary>
    public string ConsumerGroup { get; set; } = "registry-audit";

    /// <summary>Stream that receives events that cannot be read or stored; <c>{Stream}:dead-letter</c> when unset.</summary>
    public string? DeadLetterStream { get; set; }

    /// <summary>The dead-letter stream in effect.</summary>
    public string DeadLetterStreamName => DeadLetterStream ?? $"{Stream}:dead-letter";
}

/// <summary>
/// Azure Data Explorer query settings.
/// </summary>
public sealed class AdxOptions
{
    /// <summary>Cluster URI, e.g. <c>https://audit.westus2.kusto.windows.net</c>.</summary>
    public string? ClusterUri { get; set; }

    /// <summary>Database.</summary>
    public string Database { get; set; } = "audit";

    /// <summary>Hot table (ingested from Event Hubs).</summary>
    public string HotTable { get; set; } = "AuditEvents";

    /// <summary>External table over the immutable Blob archive (cold tier).</summary>
    public string ArchiveTable { get; set; } = "AuditArchive";

    /// <summary>Hot retention; older events are read from the archive.</summary>
    public TimeSpan HotRetention { get; set; } = TimeSpan.FromDays(90);
}

/// <summary>
/// Invocation audit query backends.
/// </summary>
public enum AuditQueryStore
{
    /// <summary>PostgreSQL table filled by development ingestion.</summary>
    Postgres,

    /// <summary>Azure Data Explorer (hot table plus archive external table).</summary>
    Adx,
}
