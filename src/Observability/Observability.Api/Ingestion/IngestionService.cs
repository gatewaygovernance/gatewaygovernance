using System.Diagnostics.Metrics;
using Microsoft.Extensions.Options;
using Observability.Core.Directory;
using Observability.Core.Ingestion;
using Observability.Core.Model;
using Observability.Core.Otlp;
using Observability.Core.Storage;

namespace Observability.Api.Ingestion;

/// <summary>
/// The outcome of one export.
/// </summary>
/// <param name="Accepted">Whether the export was written; <c>false</c> means the service was saturated.</param>
/// <param name="Stored">Spans stored.</param>
/// <param name="Rejected">Spans rejected as malformed.</param>
public sealed record IngestResult(bool Accepted, int Stored, int Rejected);

/// <summary>
/// Ingests OTLP exports (ADR-0023 decisions 2 and 3): decodes, looks up which agents may keep content, normalizes and
/// writes durably before acknowledging. A bounded number of writes run at once; the rest are told to retry, which
/// every OTLP exporter does, so a burst is absorbed upstream rather than dropped.
/// </summary>
internal sealed class IngestionService : IDisposable
{
    /// <summary>Meter name.</summary>
    public const string MeterName = "Observability.Ingestion";

    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> Spans = Meter.CreateCounter<long>("observability.ingest.spans");
    private static readonly Counter<long> Dropped = Meter.CreateCounter<long>("observability.ingest.dropped");
    private static readonly Counter<long> Saturated = Meter.CreateCounter<long>("observability.ingest.saturated");

    private readonly SemaphoreSlim _writes;
    private readonly IObservabilityStore _store;
    private readonly IAgentDirectory _directory;
    private readonly SpanNormalizer _normalizer;
    private readonly TimeProvider _clock;
    private readonly ILogger<IngestionService> _logger;

    /// <summary>
    /// Creates the service.
    /// </summary>
    /// <param name="options">Settings.</param>
    /// <param name="store">Store.</param>
    /// <param name="directory">Registry agents.</param>
    /// <param name="normalizer">Span normalizer.</param>
    /// <param name="clock">Time source.</param>
    /// <param name="logger">Logger.</param>
    public IngestionService(IOptions<ObservabilityOptions> options, IObservabilityStore store, IAgentDirectory directory, SpanNormalizer normalizer, TimeProvider clock, ILogger<IngestionService> logger)
    {
        _writes = new SemaphoreSlim(options.Value.MaxConcurrentWrites, options.Value.MaxConcurrentWrites);
        _store = store;
        _directory = directory;
        _normalizer = normalizer;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Ingests one export.
    /// </summary>
    /// <param name="body">Request body.</param>
    /// <param name="contentType">Content type.</param>
    /// <param name="workloadCaller">Whether the caller exports directly as a workload.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outcome.</returns>
    /// <exception cref="FormatException">When the body is not an OTLP export.</exception>
    public async Task<IngestResult> IngestAsync(byte[] body, string? contentType, bool workloadCaller, CancellationToken cancellationToken)
    {
        if (!await _writes.WaitAsync(TimeSpan.Zero, cancellationToken))
        {
            Saturated.Add(1);
            return new IngestResult(false, 0, 0);
        }

        try
        {
            // Decoding (a JSON export builds a whole document) happens inside the write limit, so concurrent large
            // exports cannot exhaust memory outside it.
            var request = OtlpDecoder.Decode(body, contentType);
            var allowed = await ContentAllowedAsync(SpanNormalizer.PlatformAgents(request, workloadCaller), cancellationToken);
            var batch = _normalizer.Normalize(request, workloadCaller, allowed.Contains, _clock.GetUtcNow());
            var rejected = batch.Rejected + await WriteAsync(batch.Spans, cancellationToken);
            Spans.Add(batch.Spans.Count);
            Dropped.Add(batch.DroppedAttributes, new KeyValuePair<string, object?>("what", "attribute"));
            Dropped.Add(batch.DroppedContent, new KeyValuePair<string, object?>("what", "content"));
            if (rejected > 0) _logger.LogWarning("Rejected {Count} malformed spans.", rejected);
            return new IngestResult(true, batch.Spans.Count, rejected);
        }
        finally
        {
            _writes.Release();
        }
    }

    /// <summary>
    /// The agents that may keep content: registered and handling no regulated data. When the registry cannot be read,
    /// no agent may, so content is dropped and the spans are still stored.
    /// </summary>
    private async Task<HashSet<Guid>> ContentAllowedAsync(IReadOnlySet<Guid> agents, CancellationToken cancellationToken)
    {
        var allowed = new HashSet<Guid>();
        try
        {
            foreach (var agentId in agents)
            {
                if (await _directory.FindAsync(agentId, cancellationToken) is { HandlesRegulatedData: false }) allowed.Add(agentId);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "The registry could not be read; captured content in this export is dropped.");
            allowed.Clear();
        }

        return allowed;
    }

    /// <summary>
    /// Writes a batch. When the store refuses the data itself (a data or constraint error, which no retry fixes), the
    /// spans are written one by one and only the refused ones are rejected, so one bad span never fails the others or
    /// turns the export into an endless retry. Transient failures still propagate as retryable.
    /// </summary>
    /// <returns>Spans rejected.</returns>
    private async Task<int> WriteAsync(IReadOnlyList<SpanRecord> spans, CancellationToken cancellationToken)
    {
        try
        {
            await _store.WriteAsync(spans, cancellationToken);
            return 0;
        }
        catch (System.Data.Common.DbException ex) when (IsDataError(ex))
        {
            var rejected = 0;
            foreach (var span in spans)
            {
                try
                {
                    await _store.WriteAsync([span], cancellationToken);
                }
                catch (System.Data.Common.DbException one) when (IsDataError(one))
                {
                    rejected++;
                }
            }

            return rejected;
        }
    }

    /// <summary>
    /// Whether a database error is about the data (SQLSTATE classes 22 and 23) rather than the database.
    /// </summary>
    private static bool IsDataError(System.Data.Common.DbException ex) => ex.SqlState is { Length: 5 } state && (state.StartsWith("22", StringComparison.Ordinal) || state.StartsWith("23", StringComparison.Ordinal));

    /// <inheritdoc />
    public void Dispose() => _writes.Dispose();
}
