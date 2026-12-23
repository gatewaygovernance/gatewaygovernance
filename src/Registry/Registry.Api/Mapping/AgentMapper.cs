using Registry.Domain.Compliance;
using ContractAgents = Registry.Contracts.Agents;
using DomainAgents = Registry.Domain.Agents;

namespace Registry.Api.Mapping;

/// <summary>
/// Maps agents between the API contracts and the domain.
/// </summary>
public static class AgentMapper
{
    /// <summary>
    /// Converts a create/update request into a domain definition. Missing lists are treated as empty.
    /// </summary>
    /// <param name="request">API request.</param>
    /// <returns>The domain definition.</returns>
    public static DomainAgents.AgentDefinition ToDefinition(this ContractAgents.AgentRequest request) => new(
        request.Name,
        request.SponsorId,
        request.OperatorId,
        request.ReviewerId,
        request.Class is { } declared ? EnumMapper.Map<DomainAgents.AgentClass>(declared) : null,
        request.RiskTier,
        request.SensitiveDataCategories ?? [],
        request.BusinessThemeId,
        EnumMapper.Map<DomainAgents.CreatedVia>(request.CreatedVia),
        request.RegistrationCommit,
        (request.Environments ?? []).Select(ToEnvironment).ToList(),
        (request.ModelsUsed ?? []).Select(m => new DomainAgents.ModelUsed(m.VendorId, m.ModelId)).ToList(),
        (request.Connectors ?? []).Select(c => new DomainAgents.Connector(c.McpServerKey, c.VendorId, c.SdkVersion, c.ScaffoldVersion)).ToList(),
        request.Purpose,
        request.Audience,
        (request.Escalation ?? []).Select(r => new DomainAgents.EscalationRoute(r.Severity, r.Role, r.Channel, r.AckSlaMinutes)).ToList(),
        request.Runtime is { } runtime ? new Registry.Domain.Catalog.ServerStack(runtime.SdkName, runtime.SdkVersion, runtime.ScaffoldVersion, runtime.ProtocolVersion) : null);

    /// <summary>
    /// Converts a registered environment into its domain value.
    /// </summary>
    /// <param name="environment">API environment.</param>
    /// <returns>The domain environment.</returns>
    public static DomainAgents.AgentEnvironment ToEnvironment(this ContractAgents.AgentEnvironmentDto environment) => new(
        EnumMapper.Map<DomainAgents.EnvironmentType>(environment.EnvironmentType),
        environment.IdentityPrincipalId,
        environment.IdentityProvider,
        environment.CredentialKind is { } kind ? EnumMapper.Map<DomainAgents.CredentialKind>(kind) : DomainAgents.CredentialKind.Federated,
        environment.BoundaryTags,
        environment.SponsorOverrideId);

    /// <summary>
    /// Maps an agent to its response, deriving <c>handlesRegulatedData</c> from the active profiles.
    /// </summary>
    /// <param name="agent">Domain agent.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <returns>The API response.</returns>
    public static ContractAgents.AgentResponse ToResponse(this DomainAgents.Agent agent, ComplianceContext compliance) => new(
        agent.Id,
        agent.ExternalKey,
        agent.Name,
        agent.SponsorId,
        agent.OperatorId,
        agent.ReviewerId,
        EnumMapper.Map<ContractAgents.AgentClass>(agent.Class),
        agent.RiskTier,
        agent.SensitiveDataCategories,
        agent.HandlesRegulatedData(compliance),
        agent.BusinessThemeId,
        EnumMapper.Map<ContractAgents.CreatedVia>(agent.CreatedVia),
        agent.RegistrationCommit,
        EnumMapper.Map<ContractAgents.LifecycleState>(agent.LifecycleState),
        agent.Environments
            .Select(e => new ContractAgents.AgentEnvironmentDto(
                EnumMapper.Map<ContractAgents.EnvironmentType>(e.EnvironmentType),
                e.IdentityPrincipalId,
                e.IdentityProvider,
                EnumMapper.Map<ContractAgents.CredentialKind>(e.CredentialKind),
                e.BoundaryTags,
                e.SponsorOverrideId,
                EnumMapper.Map<ContractAgents.IdentityState>(e.State),
                e.LastSeenAt))
            .ToList(),
        agent.ModelsUsed.Select(m => new ContractAgents.ModelUsedDto(m.VendorId, m.ModelId)).ToList(),
        agent.Connectors.Select(c => new ContractAgents.ConnectorDto(c.McpServerKey, c.VendorId, c.SdkVersion, c.ScaffoldVersion)).ToList(),
        agent.CreatedAt,
        agent.UpdatedAt,
        agent.Purpose,
        agent.Audience,
        agent.ExpiresAt,
        agent.RecertificationDueAt,
        agent.LastRecertifiedAt,
        agent.SponsorReassignmentDueAt,
        agent.Escalation.Select(r => new ContractAgents.EscalationRouteDto(r.Severity, r.Role, r.Channel, r.AckSlaMinutes)).ToList(),
        CatalogMapper.StackDto(agent.Runtime));
}
