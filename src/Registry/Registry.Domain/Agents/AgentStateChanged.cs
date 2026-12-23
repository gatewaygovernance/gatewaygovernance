using Registry.Domain.Common;

namespace Registry.Domain.Agents;

/// <summary>
/// Domain event raised when an agent changes lifecycle state. Written to the outbox so both gateways and the
/// reconciliation job learn about the change (e.g. a suspension takes effect on the next call).
/// </summary>
/// <param name="AgentId">Agent whose state changed.</param>
/// <param name="From">Previous state.</param>
/// <param name="To">New state.</param>
/// <param name="Reason">Optional reason supplied by the actor.</param>
/// <param name="OccurredAt">Time of the change.</param>
public sealed record AgentStateChanged(Guid AgentId, LifecycleState From, LifecycleState To, string? Reason, DateTimeOffset OccurredAt) : IDomainEvent;
