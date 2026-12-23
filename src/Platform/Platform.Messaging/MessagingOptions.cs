namespace Platform.Messaging;

/// <summary>
/// Messaging configuration bound from the <c>Messaging</c> section.
/// </summary>
public sealed class MessagingOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Messaging";

    /// <summary>Transport provider.</summary>
    public MessagingProvider Provider { get; set; } = MessagingProvider.ServiceBus;

    /// <summary>Subscription name used by this service (e.g. <c>mcp-gateway</c>).</summary>
    public string SubscriptionName { get; set; } = string.Empty;

    /// <summary>
    /// Service Bus namespace host (e.g. <c>contoso.servicebus.windows.net</c>). Authenticated with managed identity;
    /// this is the production setting.
    /// </summary>
    public string? ServiceBusNamespace { get; set; }

    /// <summary>
    /// Service Bus connection string. Only for the local emulator; ignored when <see cref="ServiceBusNamespace"/> is set.
    /// </summary>
    public string? ServiceBusConnectionString { get; set; }

    /// <summary>Redis connection string for the Redis Streams provider.</summary>
    public string? RedisConnectionString { get; set; }
}

/// <summary>
/// Available messaging transports.
/// </summary>
public enum MessagingProvider
{
    /// <summary>Azure Service Bus topics and subscriptions (production).</summary>
    ServiceBus,

    /// <summary>Redis Streams with consumer groups (local development and integration tests).</summary>
    Redis,

    /// <summary>In-process channels (unit tests; single process only).</summary>
    InMemory,
}
