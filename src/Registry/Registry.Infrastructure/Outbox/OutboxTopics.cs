using Platform.Messaging;
using Registry.Domain.Agents;
using Registry.Domain.BreakGlass;
using Registry.Domain.Catalog;
using Registry.Domain.Common;
using Registry.Domain.Contracts;

namespace Registry.Infrastructure.Outbox;

/// <summary>
/// Maps domain event types to integration topics. Every event type the registry raises must be listed, so a new
/// event cannot be silently dropped.
/// </summary>
internal static class OutboxTopics
{
    private static readonly IReadOnlyDictionary<Type, string> Topics = new Dictionary<Type, string>
    {
        [typeof(AgentStateChanged)] = IntegrationTopics.AgentStateChanged,
        [typeof(AgentLifecycleEvent)] = IntegrationTopics.AgentLifecycle,
        [typeof(ContractChanged)] = IntegrationTopics.ContractChanged,
        [typeof(CatalogChanged)] = IntegrationTopics.CatalogChanged,
        [typeof(BreakGlassChanged)] = IntegrationTopics.ContractChanged,
    };

    /// <summary>
    /// Returns the topic for a domain event.
    /// </summary>
    /// <param name="domainEvent">The event.</param>
    /// <returns>Topic name.</returns>
    /// <exception cref="InvalidOperationException">When the event type has no topic mapping.</exception>
    public static string For(IDomainEvent domainEvent) =>
        Topics.TryGetValue(domainEvent.GetType(), out var topic)
            ? topic
            : throw new InvalidOperationException($"No integration topic is mapped for {domainEvent.GetType().Name}.");
}
