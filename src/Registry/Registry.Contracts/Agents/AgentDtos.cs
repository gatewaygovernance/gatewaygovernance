namespace Registry.Contracts.Agents;

/// <summary>An environment in which the agent runs, and its identity there (ADR-0012).</summary>
/// <param name="EnvironmentType">Environment kind.</param>
/// <param name="IdentityPrincipalId">Identity principal used in that environment.</param>
/// <param name="IdentityProvider">Gateway identity provider that vouches for it, if fixed.</param>
/// <param name="CredentialKind">What it authenticates with (default federated).</param>
/// <param name="BoundaryTags">Where it may run.</param>
/// <param name="SponsorOverrideId">Sponsor for this environment only.</param>
/// <param name="State">Identity state (responses only).</param>
/// <param name="LastSeenAt">When the gateway last saw it (responses only).</param>
public sealed record AgentEnvironmentDto(
    EnvironmentType EnvironmentType,
    string IdentityPrincipalId,
    string? IdentityProvider = null,
    CredentialKind? CredentialKind = null,
    IReadOnlyList<string>? BoundaryTags = null,
    Guid? SponsorOverrideId = null,
    IdentityState? State = null,
    DateTimeOffset? LastSeenAt = null);

/// <summary>Request to change one environment's identity state.</summary>
/// <param name="State">New state.</param>
/// <param name="Reason">Why (recorded on the change event).</param>
public sealed record IdentityStateRequest(IdentityState State, string Reason);

/// <summary>Request to replace an agent's identities (identity administrators; the only way outside Draft).</summary>
/// <param name="Environments">The full new set; disabled identities are kept even when omitted.</param>
/// <param name="Reason">Why (recorded on the lifecycle events).</param>
public sealed record IdentitiesRequest(IReadOnlyList<AgentEnvironmentDto> Environments, string Reason);

/// <summary>A model the agent uses.</summary>
/// <param name="VendorId">Vendor providing the model.</param>
/// <param name="ModelId">Provider's model identifier.</param>
public sealed record ModelUsedDto(Guid VendorId, string ModelId);

/// <summary>An MCP connector the agent uses.</summary>
/// <param name="McpServerKey">Catalog key of the MCP server.</param>
/// <param name="VendorId">Vendor supplying the connector, or <c>null</c> for first-party.</param>
/// <param name="SdkVersion">MCP SDK version.</param>
/// <param name="ScaffoldVersion">Internal scaffold version.</param>
public sealed record ConnectorDto(string McpServerKey, Guid? VendorId, string? SdkVersion, string? ScaffoldVersion);

/// <summary>Request body to register or update an agent.</summary>
/// <param name="ExternalKey">Stable external key; ignored on update.</param>
/// <param name="Name">Display name.</param>
/// <param name="SponsorId">Accountable sponsor.</param>
/// <param name="OperatorId">Operator, if assigned.</param>
/// <param name="ReviewerId">Reviewer, if assigned.</param>
/// <param name="Class">Agent classification; optional, assigned by <paramref name="CreatedVia"/> (agent-class). A contradicting value is refused.</param>
/// <param name="RiskTier">Risk tier 1-4.</param>
/// <param name="SensitiveDataCategories">Sensitive data category ids from the active compliance profiles.</param>
/// <param name="BusinessThemeId">Business theme.</param>
/// <param name="CreatedVia">Creation path.</param>
/// <param name="RegistrationCommit">Git commit that registered the agent.</param>
/// <param name="Environments">Environments and identity principals.</param>
/// <param name="ModelsUsed">Models used.</param>
/// <param name="Connectors">MCP connectors used.</param>
/// <param name="Purpose">What the agent is for.</param>
/// <param name="Audience">Who it serves: <c>internal</c>, <c>partner</c> or <c>public</c>.</param>
/// <param name="Escalation">Alert routes by severity.</param>
/// <param name="Runtime">Runtime stack (SDK, framework as scaffold, MCP revision).</param>
public sealed record AgentRequest(
    string ExternalKey,
    string Name,
    Guid SponsorId,
    Guid? OperatorId,
    Guid? ReviewerId,
    AgentClass? Class,
    int RiskTier,
    IReadOnlyList<string> SensitiveDataCategories,
    Guid BusinessThemeId,
    CreatedVia CreatedVia,
    string? RegistrationCommit,
    IReadOnlyList<AgentEnvironmentDto> Environments,
    IReadOnlyList<ModelUsedDto> ModelsUsed,
    IReadOnlyList<ConnectorDto> Connectors,
    string? Purpose = null,
    string? Audience = null,
    IReadOnlyList<EscalationRouteDto>? Escalation = null,
    Registry.Contracts.Catalog.ServerStackDto? Runtime = null);

/// <summary>Where an alert of one severity goes (CP-O04).</summary>
/// <param name="Severity"><c>info</c>, <c>warn</c> or <c>critical</c>.</param>
/// <param name="Role">Receiving role or team.</param>
/// <param name="Channel">Delivery channel.</param>
/// <param name="AckSlaMinutes">Acknowledgement SLA in minutes.</param>
public sealed record EscalationRouteDto(string Severity, string Role, string Channel, int AckSlaMinutes);

/// <summary>An agent registration as returned by the API.</summary>
/// <param name="Id">Agent id.</param>
/// <param name="ExternalKey">Stable external key.</param>
/// <param name="Name">Display name.</param>
/// <param name="SponsorId">Accountable sponsor.</param>
/// <param name="OperatorId">Operator.</param>
/// <param name="ReviewerId">Reviewer.</param>
/// <param name="Class">Agent classification.</param>
/// <param name="RiskTier">Risk tier.</param>
/// <param name="SensitiveDataCategories">Sensitive data category ids.</param>
/// <param name="HandlesRegulatedData">Whether any category is regulated under the active profiles.</param>
/// <param name="BusinessThemeId">Business theme.</param>
/// <param name="CreatedVia">Creation path.</param>
/// <param name="RegistrationCommit">Registering commit.</param>
/// <param name="LifecycleState">Current lifecycle state.</param>
/// <param name="Environments">Environments.</param>
/// <param name="ModelsUsed">Models used.</param>
/// <param name="Connectors">Connectors used.</param>
/// <param name="CreatedAt">Registration time.</param>
/// <param name="UpdatedAt">Last change time.</param>
/// <param name="Purpose">What the agent is for.</param>
/// <param name="Audience">Who it serves.</param>
/// <param name="ExpiresAt">Expiry (ADR-0012).</param>
/// <param name="RecertificationDueAt">Next recertification.</param>
/// <param name="LastRecertifiedAt">Last recertification.</param>
/// <param name="SponsorReassignmentDueAt">Deadline to reassign a departed sponsor, if one left.</param>
/// <param name="Escalation">Alert routes by severity.</param>
/// <param name="Runtime">Runtime stack.</param>
public sealed record AgentResponse(
    Guid Id,
    string ExternalKey,
    string Name,
    Guid SponsorId,
    Guid? OperatorId,
    Guid? ReviewerId,
    AgentClass Class,
    int RiskTier,
    IReadOnlyList<string> SensitiveDataCategories,
    bool HandlesRegulatedData,
    Guid BusinessThemeId,
    CreatedVia CreatedVia,
    string? RegistrationCommit,
    LifecycleState LifecycleState,
    IReadOnlyList<AgentEnvironmentDto> Environments,
    IReadOnlyList<ModelUsedDto> ModelsUsed,
    IReadOnlyList<ConnectorDto> Connectors,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? Purpose = null,
    string? Audience = null,
    DateTimeOffset? ExpiresAt = null,
    DateTimeOffset? RecertificationDueAt = null,
    DateTimeOffset? LastRecertifiedAt = null,
    DateTimeOffset? SponsorReassignmentDueAt = null,
    IReadOnlyList<EscalationRouteDto>? Escalation = null,
    Registry.Contracts.Catalog.ServerStackDto? Runtime = null);
