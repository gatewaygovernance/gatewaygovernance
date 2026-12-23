using Registry.Contracts.Catalog;
using Platform.Policy;
using Registry.Domain.Compliance;
using DomainCatalog = Registry.Domain.Catalog;

namespace Registry.Api.Mapping;

/// <summary>
/// Maps MCP server registrations between the API contracts and the domain, including the gateway view.
/// </summary>
public static class CatalogMapper
{
    /// <summary>
    /// Converts a registration request into a domain definition.
    /// </summary>
    /// <param name="request">API request.</param>
    /// <returns>The domain definition.</returns>
    public static DomainCatalog.McpServerDefinition ToDefinition(this McpServerRequest request) => new(
        request.Name,
        request.Endpoint,
        request.Version,
        request.OwnerId,
        request.TokenAudience,
        EnumMapper.Map<DomainCatalog.CredentialForwarding>(request.Forwarding),
        (request.Tools ?? []).Select(t => new DomainCatalog.ToolDefinition(
            t.Name,
            t.Description,
            t.InputSchema,
            t.OutputSchema,
            t.DataClasses ?? [],
            t.RequiredScope,
            EnumMapper.Map<DomainCatalog.ToolAttestationStatus>(t.AttestationStatus),
            t.InspectionMode is { } mode ? EnumMapper.Map<InspectionMode>(mode) : null,
            t.DataClassesWritten,
            t.Writes,
            t.Idempotent,
            t.DefaultCallsPerMinute)).ToList(),
        request.RegistrationCommit,
        request.MergedAt,
        (request.Prompts ?? []).Select(p => new DomainCatalog.PromptDefinition(
            p.Name,
            p.Description,
            (p.Arguments ?? []).Select(a => new DomainCatalog.PromptArgumentDefinition(a.Name, a.Description, a.Required)).ToList(),
            p.DataClasses ?? [],
            p.RequiredScope,
            EnumMapper.Map<DomainCatalog.ToolAttestationStatus>(p.AttestationStatus),
            p.InspectionMode is { } mode ? EnumMapper.Map<InspectionMode>(mode) : null)).ToList(),
        (request.Resources ?? []).Select(r => new DomainCatalog.ResourceDefinition(
            r.Name,
            r.Uri,
            r.UriTemplate,
            r.Description,
            r.MimeType,
            r.DataClasses ?? [],
            r.RequiredScope,
            EnumMapper.Map<DomainCatalog.ToolAttestationStatus>(r.AttestationStatus),
            r.InspectionMode is { } mode ? EnumMapper.Map<InspectionMode>(mode) : null)).ToList(),
        request.InjectedCredential is { } c
            ? new DomainCatalog.InjectedCredential(c.SecretRef, c.HeaderName, c.Scheme, c.OwnerId, c.RotationDays, c.DeviationReference)
            : null,
        request.Stack is { } stack ? new DomainCatalog.ServerStack(stack.SdkName, stack.SdkVersion, stack.ScaffoldVersion, stack.ProtocolVersion) : null,
        request.ManifestSignature,
        new DomainCatalog.ServerOperations(request.RunbookUrl, request.OnCall),
        (request.Egress ?? []).Select(e => new DomainCatalog.EgressRule(e.Host, e.Port, e.Cidr)).ToList(),
        request.Bounds is { } b ? new DomainCatalog.ServerBounds(b.TimeoutSeconds, b.MaxResponseBytes, b.MaxItems) : null);

    /// <summary>
    /// Maps a server to its API response.
    /// </summary>
    /// <param name="server">Domain server.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <returns>The API response.</returns>
    public static McpServerResponse ToResponse(this DomainCatalog.McpServer server, ComplianceContext compliance) => new(
        server.Id,
        server.Key,
        server.Name,
        server.Endpoint,
        server.Version,
        server.OwnerId,
        server.TokenAudience,
        EnumMapper.Map<CredentialForwarding>(server.Forwarding),
        server.ForwardingException is { } e ? new ForwardingExceptionDto(e.ApproverId, e.Reason, e.GrantedAt, e.ExpiresAt) : null,
        EnumMapper.Map<ServerStatus>(server.Status),
        server.HandlesRegulatedData(compliance),
        server.Tools.Select(t => new ToolResponse(
            t.Name,
            t.Description,
            t.InputSchema,
            t.OutputSchema,
            t.DataClasses,
            Categories(t, compliance),
            t.RequiredScope,
            EnumMapper.Map<ToolAttestationStatus>(t.AttestationStatus),
            t.ManifestHash,
            Mode(t.InspectionMode),
            t.DataClassesWritten,
            t.Writes,
            t.Idempotent,
            t.DefaultCallsPerMinute)).ToList(),
        server.RegistrationCommit,
        server.MergedAt,
        server.ActivatedAt,
        server.CreatedAt,
        server.UpdatedAt,
        server.Prompts.Select(p => new PromptResponse(
            p.Name,
            p.Description,
            p.Arguments.Select(a => new PromptArgumentSpec(a.Name, a.Description, a.Required)).ToList(),
            p.DataClasses,
            Categories(p, compliance),
            p.RequiredScope,
            EnumMapper.Map<ToolAttestationStatus>(p.AttestationStatus),
            p.ManifestHash,
            Mode(p.InspectionMode))).ToList(),
        server.Resources.Select(r => new ResourceResponse(
            r.Name,
            r.Uri,
            r.UriTemplate,
            r.Description,
            r.MimeType,
            r.DataClasses,
            Categories(r, compliance),
            r.RequiredScope,
            EnumMapper.Map<ToolAttestationStatus>(r.AttestationStatus),
            r.ManifestHash,
            Mode(r.InspectionMode))).ToList(),
        server.InjectedCredential is { } c
            ? new InjectedCredentialDto(c.SecretRef, c.HeaderName, c.Scheme, c.OwnerId, c.RotationDays, c.DeviationReference)
            : null,
        StackDto(server.Stack),
        server.SignatureKeyId,
        DomainCatalog.ServerManifest.Digest(server),
        server.Operations?.RunbookUrl,
        server.Operations?.OnCall,
        server.Egress.Select(e => new EgressRuleDto(e.Host, e.Port, e.Cidr)).ToList(),
        server.Bounds is { } bounds ? new ServerBoundsSpec(bounds.TimeoutSeconds, bounds.MaxResponseBytes, bounds.MaxItems) : null);

    /// <summary>
    /// Maps a stack to its DTO.
    /// </summary>
    /// <param name="stack">Domain stack.</param>
    /// <returns>The DTO, or <c>null</c>.</returns>
    public static ServerStackDto? StackDto(DomainCatalog.ServerStack? stack) =>
        stack is null ? null : new ServerStackDto(stack.SdkName, stack.SdkVersion, stack.ScaffoldVersion, stack.ProtocolVersion);

    /// <summary>
    /// Maps a server to the gateway's catalog view.
    /// </summary>
    /// <param name="server">Domain server.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <returns>The gateway DTO.</returns>
    public static CatalogServerDto ToGatewayDto(this DomainCatalog.McpServer server, ComplianceContext compliance) => new(
        server.Key,
        server.Name,
        server.Endpoint,
        server.Version,
        server.TokenAudience,
        ForwardingName(server.Forwarding),
        server.HandlesRegulatedData(compliance),
        server.Tools.Select(t => new CatalogToolDto(
            t.Name,
            t.Description,
            t.InputSchema,
            t.OutputSchema,
            t.DataClasses,
            Categories(t, compliance),
            t.RequiredScope,
            Attested(t),
            t.ManifestHash,
            GatewayMode(t),
            t.Writes,
            t.Idempotent,
            t.DataClassesWritten)).ToList(),
        server.Prompts.Select(p => new CatalogPromptDto(
            p.Name,
            p.Description,
            p.Arguments.Select(a => new PromptArgumentDto(a.Name, a.Description, a.Required)).ToList(),
            p.DataClasses,
            Categories(p, compliance),
            p.RequiredScope,
            Attested(p),
            p.ManifestHash,
            GatewayMode(p))).ToList(),
        server.Resources.Select(r => new CatalogResourceDto(
            r.Name,
            r.Uri,
            r.UriTemplate,
            r.Description,
            r.MimeType,
            r.DataClasses,
            Categories(r, compliance),
            r.RequiredScope,
            Attested(r),
            r.ManifestHash,
            GatewayMode(r))).ToList(),
        server.InjectedCredential is { } c ? new GatewayInjectedCredentialDto(c.SecretRef, c.HeaderName, c.Scheme) : null,
        server.Bounds is { } bounds ? new ServerBoundsDto(bounds.TimeoutSeconds, bounds.MaxResponseBytes, bounds.MaxItems) : null);

    /// <summary>
    /// Gateway (catalog wire) name of a forwarding strategy.
    /// </summary>
    private static string ForwardingName(DomainCatalog.CredentialForwarding forwarding) => forwarding switch
    {
        DomainCatalog.CredentialForwarding.TokenExchange => CredentialForwardingNames.TokenExchange,
        DomainCatalog.CredentialForwarding.GatewayInjected => CredentialForwardingNames.GatewayInjected,
        _ => CredentialForwardingNames.PassthroughMtls,
    };

    /// <summary>
    /// Sensitive categories of a capability.
    /// </summary>
    private static IReadOnlyList<string> Categories(DomainCatalog.ICatalogCapability capability, ComplianceContext compliance) =>
        DomainCatalog.CapabilityRules.SensitiveCategories(capability, compliance);

    /// <summary>
    /// API form of an inspection mode override.
    /// </summary>
    private static ToolInspectionMode? Mode(InspectionMode? mode) => mode is { } value ? EnumMapper.Map<ToolInspectionMode>(value) : null;

    /// <summary>
    /// Gateway form of an inspection mode override (lower-case).
    /// </summary>
    private static string? GatewayMode(DomainCatalog.ICatalogCapability capability) => capability.InspectionMode?.ToString().ToLowerInvariant();

    /// <summary>
    /// Whether a capability may be exposed.
    /// </summary>
    private static bool Attested(DomainCatalog.ICatalogCapability capability) => capability.AttestationStatus == DomainCatalog.ToolAttestationStatus.Attested;
}
