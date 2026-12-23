using Registry.Domain.Compliance;

namespace Registry.Domain.Catalog;

/// <summary>
/// A tool as declared in an MCP server registration.
/// </summary>
/// <param name="Name">MCP tool name.</param>
/// <param name="Description">Description shown to agents (screened for prompt injection before registration).</param>
/// <param name="InputSchema">JSON Schema of the tool arguments (must be a JSON object).</param>
/// <param name="OutputSchema">JSON Schema of the structured result, if any.</param>
/// <param name="DataClasses">Data classes (from the active profiles) the tool can return or act on.</param>
/// <param name="RequiredScope">Minimum OAuth scope requested when exchanging tokens for this tool.</param>
/// <param name="AttestationStatus">Attestation state.</param>
/// <param name="InspectionMode">Per-tool inspection mode; it can only make the profile default stricter.</param>
/// <param name="DataClassesWritten">The subset of <paramref name="DataClasses"/> the tool creates or changes (ADR-0013).</param>
/// <param name="Writes">Whether the tool changes state anywhere; <c>null</c> when undeclared, which counts as a non-idempotent write.</param>
/// <param name="Idempotent">Whether repeating a call has no further effect (meaningful for writing tools).</param>
/// <param name="DefaultCallsPerMinute">Rate ceiling when a grant sets none.</param>
public sealed record ToolDefinition(
    string Name,
    string Description,
    string InputSchema,
    string? OutputSchema,
    IReadOnlyList<string> DataClasses,
    string? RequiredScope,
    ToolAttestationStatus AttestationStatus,
    InspectionMode? InspectionMode = null,
    IReadOnlyList<string>? DataClassesWritten = null,
    bool? Writes = null,
    bool? Idempotent = null,
    int? DefaultCallsPerMinute = null);

/// <summary>
/// A prompt as declared in an MCP server registration.
/// </summary>
/// <param name="Name">MCP prompt name.</param>
/// <param name="Description">Description shown to agents (screened for prompt injection before registration).</param>
/// <param name="Arguments">Declared arguments.</param>
/// <param name="DataClasses">Data classes the rendered prompt can contain.</param>
/// <param name="RequiredScope">Minimum OAuth scope requested when exchanging tokens for this prompt.</param>
/// <param name="AttestationStatus">Attestation state.</param>
/// <param name="InspectionMode">Inspection mode override; it can only make the profile default stricter.</param>
public sealed record PromptDefinition(
    string Name,
    string? Description,
    IReadOnlyList<PromptArgumentDefinition> Arguments,
    IReadOnlyList<string> DataClasses,
    string? RequiredScope,
    ToolAttestationStatus AttestationStatus,
    InspectionMode? InspectionMode = null);

/// <summary>
/// A declared prompt argument (string-valued, per MCP).
/// </summary>
/// <param name="Name">Argument name.</param>
/// <param name="Description">Description (screened for prompt injection).</param>
/// <param name="Required">Whether the argument is required.</param>
public sealed record PromptArgumentDefinition(string Name, string? Description, bool Required);

/// <summary>
/// A resource or resource template as declared in an MCP server registration.
/// </summary>
/// <param name="Name">Resource name (what contracts grant).</param>
/// <param name="Uri">Static URI (exactly one of <paramref name="Uri"/> and <paramref name="UriTemplate"/>).</param>
/// <param name="UriTemplate">URI template using simple <c>{name}</c> variables only.</param>
/// <param name="Description">Description (screened for prompt injection).</param>
/// <param name="MimeType">MIME type.</param>
/// <param name="DataClasses">Data classes the contents can contain.</param>
/// <param name="RequiredScope">Minimum OAuth scope requested when exchanging tokens for this resource.</param>
/// <param name="AttestationStatus">Attestation state.</param>
/// <param name="InspectionMode">Inspection mode override; it can only make the profile default stricter.</param>
public sealed record ResourceDefinition(
    string Name,
    string? Uri,
    string? UriTemplate,
    string? Description,
    string? MimeType,
    IReadOnlyList<string> DataClasses,
    string? RequiredScope,
    ToolAttestationStatus AttestationStatus,
    InspectionMode? InspectionMode = null);

/// <summary>
/// The editable description of an MCP server registration.
/// </summary>
/// <param name="Name">Display name.</param>
/// <param name="Endpoint">Streamable HTTP endpoint URL.</param>
/// <param name="Version">Server version (semver).</param>
/// <param name="OwnerId">Owning person.</param>
/// <param name="TokenAudience">Audience the server validates tokens for.</param>
/// <param name="Forwarding">Credential forwarding strategy.</param>
/// <param name="Tools">Declared tools.</param>
/// <param name="RegistrationCommit">Git commit that introduced this registration.</param>
/// <param name="MergedAt">Time the registration change was merged (onboarding SLA start).</param>
/// <param name="Prompts">Declared prompts.</param>
/// <param name="Resources">Declared resources and resource templates.</param>
/// <param name="InjectedCredential">Credential the gateway injects (gateway-injected forwarding only, ID-07).</param>
/// <param name="Stack">SDK, scaffold and protocol the server is built on (ADR-0013 decision 2).</param>
/// <param name="ManifestSignature">Compact JWS over the server's manifest digest, from its build pipeline (manifest-signature).</param>
/// <param name="Operations">Runbook and on-call (MS-O02).</param>
/// <param name="Egress">Destinations the server may reach (MS-11).</param>
/// <param name="Bounds">Per-server limits the gateway applies (MS-F09).</param>
public sealed record McpServerDefinition(
    string Name,
    string Endpoint,
    string Version,
    Guid OwnerId,
    string TokenAudience,
    CredentialForwarding Forwarding,
    IReadOnlyList<ToolDefinition> Tools,
    string? RegistrationCommit,
    DateTimeOffset? MergedAt,
    IReadOnlyList<PromptDefinition>? Prompts = null,
    IReadOnlyList<ResourceDefinition>? Resources = null,
    InjectedCredential? InjectedCredential = null,
    ServerStack? Stack = null,
    string? ManifestSignature = null,
    ServerOperations? Operations = null,
    IReadOnlyList<EgressRule>? Egress = null,
    ServerBounds? Bounds = null);

/// <summary>
/// Deployment-level catalog rules.
/// </summary>
/// <param name="AllowInsecureEndpoints">Permit <c>http://</c> endpoints (local development only; default false).</param>
/// <param name="MaxForwardingExceptionDays">Longest forwarding exception an approver may grant.</param>
public sealed record CatalogPolicy(bool AllowInsecureEndpoints = false, int MaxForwardingExceptionDays = 90);

/// <summary>
/// An approved, time-boxed permission for a regulated-data server to use <see cref="CredentialForwarding.PassthroughMtls"/>.
/// </summary>
/// <param name="ApproverId">Approver identity.</param>
/// <param name="Reason">Justification (e.g. cross-IdP exchange unsupported).</param>
/// <param name="GrantedAt">Grant time.</param>
/// <param name="ExpiresAt">Expiry; after this the server cannot be routed with passthrough.</param>
public sealed record ForwardingException(string ApproverId, string Reason, DateTimeOffset GrantedAt, DateTimeOffset ExpiresAt);
