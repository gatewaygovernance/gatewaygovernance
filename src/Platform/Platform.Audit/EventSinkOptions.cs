namespace Platform.Audit;

/// <summary>
/// Settings for one event sink (the audit sink is bound from <c>Audit</c>, the SIEM sink from <c>Siem</c>).
/// </summary>
public sealed class EventSinkOptions
{
    /// <summary>Where events go.</summary>
    public EventTransportKind Transport { get; set; } = EventTransportKind.EventHubs;

    /// <summary>
    /// Wire format: <c>Native</c> (<c>audit-event.v1</c>) or <c>Ocsf</c> (OCSF 1.9.0, for a SIEM that normalizes to it).
    /// The audit record (a fail-closed sink) is always native.
    /// </summary>
    public EventFormat Format { get; set; } = EventFormat.Native;

    /// <summary>
    /// Whether the sink is a control (audit): when its backlog reaches <see cref="FailClosedBacklog"/> callers must stop
    /// serving requests, and undelivered events are retried indefinitely rather than dropped. A best-effort sink (SIEM)
    /// drops the oldest events instead.
    /// </summary>
    public bool FailClosed { get; set; } = true;

    /// <summary>Events buffered in memory.</summary>
    public int Capacity { get; set; } = 20_000;

    /// <summary>Backlog at which a fail-closed sink stops accepting new requests (kept below capacity so in-flight requests can still record).</summary>
    public int FailClosedBacklog { get; set; } = 10_000;

    /// <summary>Events per transport call.</summary>
    public int BatchSize { get; set; } = 200;

    /// <summary>Longest wait to fill a batch.</summary>
    public TimeSpan FlushInterval { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Longest backoff between delivery retries.</summary>
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Delivery attempts per batch before a best-effort sink drops it.</summary>
    public int BestEffortAttempts { get; set; } = 5;

    /// <summary>Event Hubs fully qualified namespace (managed identity), e.g. <c>ns.servicebus.windows.net</c>.</summary>
    public string? EventHubsNamespace { get; set; }

    /// <summary>Event hub name.</summary>
    public string? EventHubName { get; set; }

    /// <summary>Event Hubs connection string (local emulator only; production uses managed identity).</summary>
    public string? EventHubsConnectionString { get; set; }

    /// <summary>Redis connection string (Redis Streams, development).</summary>
    public string? RedisConnectionString { get; set; }

    /// <summary>Redis stream key.</summary>
    public string RedisStream { get; set; } = "audit:events";

    /// <summary>HTTPS endpoint (SIEM webhook, e.g. a custom-logs collector).</summary>
    public string? HttpEndpoint { get; set; }

    /// <summary>Header carrying the webhook credential (value from Key Vault).</summary>
    public string? HttpAuthHeader { get; set; }

    /// <summary>Webhook credential.</summary>
    public string? HttpAuthValue { get; set; }

    /// <summary>
    /// Validates settings for the chosen transport.
    /// </summary>
    /// <param name="name">Sink name for messages.</param>
    /// <exception cref="InvalidOperationException">On incomplete or insecure settings.</exception>
    public void Validate(string name)
    {
        if (Capacity <= 0 || BatchSize <= 0 || FailClosedBacklog <= 0 || FailClosedBacklog >= Capacity)
        {
            throw new InvalidOperationException($"{name}: Capacity, BatchSize and FailClosedBacklog must be positive, with FailClosedBacklog below Capacity.");
        }

        if (FailClosed && Format != EventFormat.Native)
        {
            throw new InvalidOperationException($"{name}: the audit record is written in its native format (audit-event.v1); Format applies only to a best-effort (SIEM) sink.");
        }

        switch (Transport)
        {
            case EventTransportKind.EventHubs when string.IsNullOrEmpty(EventHubName) || (string.IsNullOrEmpty(EventHubsNamespace) && string.IsNullOrEmpty(EventHubsConnectionString)):
                throw new InvalidOperationException($"{name}: Event Hubs requires EventHubName and EventHubsNamespace (or a connection string for the emulator).");
            case EventTransportKind.Redis when string.IsNullOrEmpty(RedisConnectionString):
                throw new InvalidOperationException($"{name}: Redis requires RedisConnectionString.");
            case EventTransportKind.Http when !Uri.TryCreate(HttpEndpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttps:
                throw new InvalidOperationException($"{name}: Http requires an HTTPS HttpEndpoint.");
        }
    }
}

/// <summary>
/// Event transports.
/// </summary>
public enum EventTransportKind
{
    /// <summary>Azure Event Hubs (production audit pipeline: Event Hubs → ADX → immutable Blob).</summary>
    EventHubs,

    /// <summary>Redis Streams (local development).</summary>
    Redis,

    /// <summary>HTTPS webhook (SIEM collectors).</summary>
    Http,

    /// <summary>Process memory (tests only).</summary>
    InMemory,

    /// <summary>Disabled (only valid for best-effort sinks).</summary>
    None,
}
