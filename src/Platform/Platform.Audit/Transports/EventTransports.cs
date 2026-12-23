using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Identity;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Producer;
using Microsoft.Extensions.Logging;
using Platform.Audit.Ocsf;
using StackExchange.Redis;

namespace Platform.Audit.Transports;

/// <summary>
/// Delivers a batch of audit events. Implementations either deliver the whole batch or throw; the sink retries.
/// </summary>
public interface IEventTransport : IAsyncDisposable
{
    /// <summary>
    /// Delivers a batch.
    /// </summary>
    /// <param name="batch">Events.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task completing when delivered.</returns>
    Task SendAsync(IReadOnlyList<AuditEvent> batch, CancellationToken cancellationToken);
}

/// <summary>
/// Shared JSON settings for audit events on the wire (camelCase, nulls omitted).
/// </summary>
public static class AuditJson
{
    /// <summary>Serializer options.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Serializes one event in a wire format.
    /// </summary>
    /// <param name="auditEvent">Event.</param>
    /// <param name="format">Wire format.</param>
    /// <returns>UTF-8 JSON.</returns>
    public static byte[] Serialize(AuditEvent auditEvent, EventFormat format) => format == EventFormat.Ocsf
        ? JsonSerializer.SerializeToUtf8Bytes(OcsfEvent.From(auditEvent), Options)
        : JsonSerializer.SerializeToUtf8Bytes(auditEvent, Options);

    /// <summary>
    /// Serializes a batch as a JSON array in a wire format.
    /// </summary>
    /// <param name="batch">Events.</param>
    /// <param name="format">Wire format.</param>
    /// <returns>UTF-8 JSON.</returns>
    public static byte[] SerializeBatch(IReadOnlyList<AuditEvent> batch, EventFormat format) => format == EventFormat.Ocsf
        ? JsonSerializer.SerializeToUtf8Bytes(new JsonArray([.. batch.Select(e => (JsonNode)OcsfEvent.From(e))]), Options)
        : JsonSerializer.SerializeToUtf8Bytes(batch, Options);
}

/// <summary>
/// Azure Event Hubs producer (managed identity in Azure). Events are sent in as few size-limited batches as possible.
/// An event too large for an empty batch can never be delivered, so retrying it would stall a fail-closed sink: it is
/// shrunk (<see cref="AuditEventShrinker"/>) and, if it still does not fit, dropped. Both are logged as critical and
/// counted in <c>platform_audit.events.oversized</c>.
/// </summary>
public sealed class EventHubsTransport : IEventTransport
{
    private readonly EventHubProducerClient _producer;
    private readonly ILogger _logger;
    private readonly EventFormat _format;
    private readonly Meter _meter = new("Platform.Audit");
    private readonly Counter<long> _oversized;

    /// <summary>
    /// Creates the producer.
    /// </summary>
    /// <param name="options">Sink options.</param>
    /// <param name="logger">Logger.</param>
    public EventHubsTransport(EventSinkOptions options, ILogger logger)
        : this(
            string.IsNullOrEmpty(options.EventHubsConnectionString)
                ? new EventHubProducerClient(options.EventHubsNamespace, options.EventHubName, new DefaultAzureCredential())
                : new EventHubProducerClient(options.EventHubsConnectionString, options.EventHubName),
            logger,
            options.Format)
    {
    }

    /// <summary>
    /// Creates the transport over a given producer (tests).
    /// </summary>
    /// <param name="producer">Producer.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="format">Wire format.</param>
    internal EventHubsTransport(EventHubProducerClient producer, ILogger logger, EventFormat format = EventFormat.Native)
    {
        _producer = producer;
        _logger = logger;
        _format = format;
        _oversized = _meter.CreateCounter<long>("platform_audit.events.oversized");
    }

    /// <inheritdoc />
    public async Task SendAsync(IReadOnlyList<AuditEvent> batch, CancellationToken cancellationToken)
    {
        var pending = new Queue<AuditEvent>(batch);
        while (pending.Count > 0)
        {
            using var eventBatch = await _producer.CreateBatchAsync(cancellationToken);
            while (pending.Count > 0 && eventBatch.TryAdd(Serialize(pending.Peek())))
            {
                pending.Dequeue();
            }

            if (eventBatch.Count == 0) AddOversized(eventBatch, pending.Dequeue());
            if (eventBatch.Count > 0) await _producer.SendAsync(eventBatch, cancellationToken);
        }
    }

    /// <summary>
    /// Adds a shrunk copy of an event that does not fit an empty batch, or drops it when even that does not fit.
    /// </summary>
    private void AddOversized(EventDataBatch eventBatch, AuditEvent oversized)
    {
        var shrunk = eventBatch.TryAdd(Serialize(AuditEventShrinker.Shrink(oversized)));
        _oversized.Add(1, new KeyValuePair<string, object?>("action", shrunk ? "shrunk" : "dropped"));
        if (shrunk)
        {
            _logger.LogCritical("Audit event {EventId} ({EventType}) exceeds the Event Hubs size limit; its fields were shortened.", oversized.EventId, oversized.EventType);
        }
        else
        {
            _logger.LogCritical("Audit event {EventId} ({EventType}) exceeds the Event Hubs size limit even shortened and was not delivered.", oversized.EventId, oversized.EventType);
        }
    }

    /// <summary>
    /// Serializes an event as Event Hubs event data.
    /// </summary>
    private EventData Serialize(AuditEvent auditEvent) => new(AuditJson.Serialize(auditEvent, _format));

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _meter.Dispose();
        await _producer.DisposeAsync();
    }
}

/// <summary>
/// Redis Streams (development): one <c>XADD</c> per event with the JSON in field <c>event</c>.
/// </summary>
/// <param name="options">Sink options.</param>
public sealed class RedisStreamTransport(EventSinkOptions options) : IEventTransport
{
    private readonly Lazy<ConnectionMultiplexer> _redis = new(() => Platform.Connections.RedisConnections.Connect(options.RedisConnectionString!));

    /// <inheritdoc />
    public async Task SendAsync(IReadOnlyList<AuditEvent> batch, CancellationToken cancellationToken)
    {
        var database = _redis.Value.GetDatabase();
        await Task.WhenAll(batch.Select(e => database.StreamAddAsync(options.RedisStream, "event", System.Text.Encoding.UTF8.GetString(AuditJson.Serialize(e, options.Format)))));
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_redis.IsValueCreated) await _redis.Value.DisposeAsync();
    }
}

/// <summary>
/// HTTPS webhook (SIEM collectors): POSTs the batch as a JSON array, in the sink's format, with the configured
/// credential header.
/// </summary>
/// <param name="options">Sink options.</param>
/// <param name="http">HTTP client.</param>
public sealed class HttpEventTransport(EventSinkOptions options, HttpClient http) : IEventTransport
{
    /// <inheritdoc />
    public async Task SendAsync(IReadOnlyList<AuditEvent> batch, CancellationToken cancellationToken)
    {
        var content = new ByteArrayContent(AuditJson.SerializeBatch(batch, options.Format));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        using var request = new HttpRequestMessage(HttpMethod.Post, options.HttpEndpoint) { Content = content };
        if (!string.IsNullOrEmpty(options.HttpAuthHeader)) request.Headers.TryAddWithoutValidation(options.HttpAuthHeader, options.HttpAuthValue);
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// Process-local transport for tests: records delivered events and can be switched to fail.
/// </summary>
public sealed class InMemoryEventTransport : IEventTransport
{
    /// <summary>Delivered events.</summary>
    public ConcurrentQueue<AuditEvent> Delivered { get; } = new();

    /// <summary>When set, every delivery fails (simulated outage).</summary>
    public bool Down { get; set; }

    /// <inheritdoc />
    public Task SendAsync(IReadOnlyList<AuditEvent> batch, CancellationToken cancellationToken)
    {
        if (Down) throw new IOException("Simulated audit transport outage.");
        foreach (var e in batch) Delivered.Enqueue(e);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// Discards events (a disabled best-effort sink).
/// </summary>
public sealed class NullEventTransport : IEventTransport
{
    /// <inheritdoc />
    public Task SendAsync(IReadOnlyList<AuditEvent> batch, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
