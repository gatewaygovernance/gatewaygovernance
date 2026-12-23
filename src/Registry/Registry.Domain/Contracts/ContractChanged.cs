using Registry.Domain.Common;

namespace Registry.Domain.Contracts;

/// <summary>
/// Raised on every contract workflow change. Gateways invalidate the agent's cached policy on receipt (RG-N02).
/// </summary>
/// <param name="ContractId">Contract id.</param>
/// <param name="AgentId">Agent the contract governs.</param>
/// <param name="Version">Contract version.</param>
/// <param name="Status">New status.</param>
/// <param name="OccurredAt">Time of the change.</param>
public sealed record ContractChanged(Guid ContractId, Guid AgentId, int Version, ContractStatus Status, DateTimeOffset OccurredAt) : IDomainEvent;
