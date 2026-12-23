using System.Diagnostics.Metrics;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Audit.Transports;

namespace Platform.Audit;

/// <summary>
/// A bounded in-memory buffer drained to a transport in batches by a background loop (plan item 4.8). Recording is a
/// non-blocking enqueue, so the request path pays microseconds, not a network call.
/// <list type="bullet">
/// <item><b>Fail-closed</b> (audit): undelivered batches are retried forever with backoff; while the backlog is at or above
/// <see cref="EventSinkOptions.FailClosedBacklog"/>, <see cref="IsAccepting"/> is false and callers must refuse work
/// (audit is a control, not telemetry).</item>
/// <item><b>Best-effort</b> (SIEM): the oldest events are dropped when full, and a batch is dropped after a few failed
/// attempts. Drops are counted and logged.</item>
/// </list>
/// </summary>
public sealed class EventSink : BackgroundService
{
    private readonly string _name;
    private readonly EventSinkOptions _options;
    private readonly IEventTransport _transport;
    private readonly ILogger _logger;
    private readonly Channel<AuditEvent> _channel;
    private readonly Meter _meter = new("Platform.Audit");
    private readonly Counter<long> _dropped;
    private readonly Counter<long> _failures;
    private readonly Counter<long> _delivered;

    /// <summary>
    /// Creates the sink.
    /// </summary>
    /// <param name="name">Sink name (metrics and logs).</param>
    /// <param name="options">Options.</param>
    /// <param name="transport">Transport.</param>
    /// <param name="logger">Logger.</param>
    public EventSink(string name, EventSinkOptions options, IEventTransport transport, ILogger logger)
    {
        options.Validate(name);
        _name = name;
        _options = options;
        _transport = transport;
        _logger = logger;
        _channel = Channel.CreateBounded<AuditEvent>(new BoundedChannelOptions(options.Capacity)
        {
            FullMode = options.FailClosed ? BoundedChannelFullMode.Wait : BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        _dropped = _meter.CreateCounter<long>("platform_audit.events.dropped");
        _failures = _meter.CreateCounter<long>("platform_audit.delivery.failures");
        _delivered = _meter.CreateCounter<long>("platform_audit.events.delivered");
        _meter.CreateObservableGauge("platform_audit.backlog", () => new Measurement<int>(Backlog, new KeyValuePair<string, object?>("sink", name)));
    }

    /// <summary>Metric tag naming this sink.</summary>
    private KeyValuePair<string, object?> Tag => new("sink", _name);

    /// <summary>Events waiting for delivery.</summary>
    public int Backlog => _channel.Reader.Count;

    /// <summary>Whether new work may proceed (always true for best-effort sinks).</summary>
    public bool IsAccepting => !_options.FailClosed || Backlog < _options.FailClosedBacklog;

    /// <summary>
    /// Enqueues an event without blocking.
    /// </summary>
    /// <param name="auditEvent">Event.</param>
    /// <returns><c>false</c> only when a fail-closed sink is completely full.</returns>
    public bool TryRecord(AuditEvent auditEvent)
    {
        if (_channel.Writer.TryWrite(auditEvent)) return true;

        _dropped.Add(1, Tag);
        _logger.LogCritical("{Sink} buffer is full; event {EventId} could not be recorded.", _name, auditEvent.EventId);
        return false;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batch = new List<AuditEvent>(_options.BatchSize);
        try
        {
            while (await _channel.Reader.WaitToReadAsync(stoppingToken))
            {
                await FillAsync(batch, stoppingToken);
                await DeliverAsync(batch, stoppingToken);
                batch.Clear();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            await DrainOnShutdownAsync(batch);
        }
    }

    /// <summary>
    /// Takes up to a batch, waiting at most the flush interval for more events.
    /// </summary>
    private async Task FillAsync(List<AuditEvent> batch, CancellationToken stoppingToken)
    {
        using var window = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        window.CancelAfter(_options.FlushInterval);
        try
        {
            while (batch.Count < _options.BatchSize)
            {
                if (_channel.Reader.TryRead(out var next)) batch.Add(next);
                else if (!await _channel.Reader.WaitToReadAsync(window.Token)) break;
            }
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            // Flush interval elapsed: send what we have.
        }
    }

    /// <summary>
    /// Delivers a batch with exponential backoff: forever for fail-closed sinks, a few attempts for best-effort ones.
    /// </summary>
    private async Task DeliverAsync(List<AuditEvent> batch, CancellationToken stoppingToken)
    {
        var delay = TimeSpan.FromTicks(Math.Min(TimeSpan.FromMilliseconds(100).Ticks, _options.MaxRetryDelay.Ticks));
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _transport.SendAsync(batch, stoppingToken);
                _delivered.Add(batch.Count, Tag);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                _failures.Add(1, Tag);
                _logger.LogError(ex, "{Sink} delivery failed (attempt {Attempt}, {Count} events, backlog {Backlog}).", _name, attempt, batch.Count, Backlog);
                if (!_options.FailClosed && attempt >= _options.BestEffortAttempts)
                {
                    _dropped.Add(batch.Count, Tag);
                    return;
                }

                await Task.Delay(delay, stoppingToken);
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, _options.MaxRetryDelay.Ticks));
            }
        }
    }

    /// <summary>
    /// On shutdown, makes a bounded final attempt to deliver what is buffered (pods drain before termination).
    /// </summary>
    private async Task DrainOnShutdownAsync(List<AuditEvent> batch)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (_channel.Reader.TryRead(out var next)) batch.Add(next);
        if (batch.Count == 0) return;

        try
        {
            await _transport.SendAsync(batch, deadline.Token);
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "{Sink} could not deliver {Count} events at shutdown.", _name, batch.Count);
        }
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        _meter.Dispose();
        base.Dispose();
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await _transport.DisposeAsync();
    }
}
