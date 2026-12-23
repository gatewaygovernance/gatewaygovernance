namespace Registry.Domain.Agents;

/// <summary>
/// An environment in which the agent runs, with the identity it authenticates as there, as registered (ADR-0012
/// decision 2). The stored <see cref="AgentIdentity"/> adds its state.
/// </summary>
/// <param name="EnvironmentType">Environment kind.</param>
/// <param name="IdentityPrincipalId">Workload identity / service principal id used in that environment.</param>
/// <param name="IdentityProvider">Gateway identity provider that vouches for the principal, if fixed.</param>
/// <param name="CredentialKind">What the identity authenticates with, so the reconciler and retirement know what to revoke.</param>
/// <param name="BoundaryTags">Where the identity may run (network zone, cluster, tenant).</param>
/// <param name="SponsorOverrideId">Sponsor for this environment only, if different from the agent's.</param>
public sealed record AgentEnvironment(
    EnvironmentType EnvironmentType,
    string IdentityPrincipalId,
    string? IdentityProvider = null,
    CredentialKind CredentialKind = CredentialKind.Federated,
    IReadOnlyList<string>? BoundaryTags = null,
    Guid? SponsorOverrideId = null)
{
    /// <summary>Boundary tags, never <c>null</c>.</summary>
    public IReadOnlyList<string> Tags => BoundaryTags ?? [];

    /// <inheritdoc />
    public bool Equals(AgentEnvironment? other) =>
        other is not null
        && EnvironmentType == other.EnvironmentType
        && IdentityPrincipalId == other.IdentityPrincipalId
        && IdentityProvider == other.IdentityProvider
        && CredentialKind == other.CredentialKind
        && SponsorOverrideId == other.SponsorOverrideId
        && Tags.SequenceEqual(other.Tags, StringComparer.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(EnvironmentType, IdentityPrincipalId, IdentityProvider, CredentialKind, SponsorOverrideId, Tags.Count);
}

/// <summary>
/// A model the agent uses, attributed to the vendor that provides it.
/// </summary>
/// <param name="VendorId">Vendor providing the model.</param>
/// <param name="ModelId">Provider's model identifier.</param>
public sealed record ModelUsed(Guid VendorId, string ModelId);

/// <summary>
/// An MCP connector (server) the agent uses.
/// </summary>
/// <param name="McpServerKey">Catalog key of the MCP server.</param>
/// <param name="VendorId">Vendor supplying the connector, or <c>null</c> for first-party connectors.</param>
/// <param name="SdkVersion">MCP SDK version the connector is built on.</param>
/// <param name="ScaffoldVersion">Internal scaffold/template version.</param>
public sealed record Connector(string McpServerKey, Guid? VendorId, string? SdkVersion, string? ScaffoldVersion);
