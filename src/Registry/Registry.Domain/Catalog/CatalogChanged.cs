using Registry.Domain.Common;

namespace Registry.Domain.Catalog;

/// <summary>
/// Raised when an MCP server registration, its tools, status or forwarding configuration changes. Gateways invalidate
/// cached manifests and policies that reference the server.
/// </summary>
/// <param name="ServerId">Server id.</param>
/// <param name="ServerKey">Server catalog key.</param>
/// <param name="Version">Server version.</param>
/// <param name="Status">Current status.</param>
/// <param name="OccurredAt">Time of the change.</param>
public sealed record CatalogChanged(Guid ServerId, string ServerKey, string Version, ServerStatus Status, DateTimeOffset OccurredAt) : IDomainEvent;
