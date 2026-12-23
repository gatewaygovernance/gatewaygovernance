namespace Registry.Contracts.Catalog;

/// <summary>Credential forwarding strategy (serialized <c>token-exchange</c> / <c>passthrough-mtls</c>).</summary>
public enum CredentialForwarding
{
    /// <summary>RFC 8693 exchange for a server-audience token.</summary>
    TokenExchange,

    /// <summary>Tokens forwarded unchanged over mTLS.</summary>
    PassthroughMtls,

    /// <summary>The gateway injects a third-party credential it holds; caller tokens are not forwarded (ID-07).</summary>
    GatewayInjected,
}

/// <summary>A third-party credential the gateway injects for a server (ID-07); the value never leaves the secret store.</summary>
/// <param name="SecretRef">Name of the secret in the gateway's mounted secret store.</param>
/// <param name="HeaderName">Header the credential is sent in.</param>
/// <param name="Scheme">Optional scheme prefix (e.g. <c>Bearer</c>).</param>
/// <param name="OwnerId">Person accountable for the credential and its rotation.</param>
/// <param name="RotationDays">Rotation schedule in days.</param>
/// <param name="DeviationReference">Reference to the approved ID-02 deviation.</param>
public sealed record InjectedCredentialDto(string SecretRef, string HeaderName, string? Scheme, Guid OwnerId, int RotationDays, string DeviationReference);

/// <summary>Catalog status of a server.</summary>
public enum ServerStatus
{
    /// <summary>Not routable.</summary>
    Draft,

    /// <summary>Routable.</summary>
    Active,

    /// <summary>Removed.</summary>
    Retired,
}

/// <summary>Tool attestation state.</summary>
public enum ToolAttestationStatus
{
    /// <summary>Awaiting attestation.</summary>
    Pending,

    /// <summary>Attested.</summary>
    Attested,

    /// <summary>Lapsed.</summary>
    Expired,
}

/// <summary>
/// Per-tool inspection mode; it can only make the compliance profile's default stricter.
/// </summary>
public enum ToolInspectionMode
{
    /// <summary>Inspect a sample of results; alert on findings.</summary>
    Sample,

    /// <summary>Inspect every result; forward it and alert on findings.</summary>
    Flag,

    /// <summary>Mask findings and forward the rest.</summary>
    Redact,

    /// <summary>Withhold results with findings.</summary>
    Block,
}

/// <summary>A tool declaration in a server registration.</summary>
/// <param name="Name">Tool name.</param>
/// <param name="Description">Description shown to agents.</param>
/// <param name="InputSchema">JSON Schema (as JSON text) of the arguments.</param>
/// <param name="OutputSchema">JSON Schema (as JSON text) of the structured result.</param>
/// <param name="DataClasses">Data classes the tool touches.</param>
/// <param name="RequiredScope">Minimum scope for token exchange.</param>
/// <param name="AttestationStatus">Attestation state.</param>
/// <param name="InspectionMode">Per-tool inspection mode (stricter than the profile default only).</param>
/// <param name="DataClassesWritten">Data classes the tool creates or changes (a subset of the data classes).</param>
/// <param name="Writes">Whether the tool changes state; required while tool-metadata is enforced.</param>
/// <param name="Idempotent">Whether repeating a call has no further effect.</param>
/// <param name="DefaultCallsPerMinute">Rate ceiling when a grant sets none.</param>
public sealed record ToolDto(
    string Name,
    string Description,
    string InputSchema,
    string? OutputSchema,
    IReadOnlyList<string> DataClasses,
    string? RequiredScope,
    ToolAttestationStatus AttestationStatus,
    ToolInspectionMode? InspectionMode = null,
    IReadOnlyList<string>? DataClassesWritten = null,
    bool? Writes = null,
    bool? Idempotent = null,
    int? DefaultCallsPerMinute = null);

/// <summary>Request body to register or re-register an MCP server under a catalog key.</summary>
/// <param name="Name">Display name.</param>
/// <param name="Endpoint">Streamable HTTP endpoint.</param>
/// <param name="Version">Semantic version.</param>
/// <param name="OwnerId">Owning person.</param>
/// <param name="TokenAudience">Audience the server validates.</param>
/// <param name="Forwarding">Credential forwarding strategy.</param>
/// <param name="Tools">Tools.</param>
/// <param name="RegistrationCommit">Git commit of the registration.</param>
/// <param name="MergedAt">Merge time of the registration change.</param>
/// <param name="Prompts">Prompts.</param>
/// <param name="Resources">Resources and resource templates.</param>
/// <param name="InjectedCredential">Credential the gateway injects (gateway-injected forwarding only).</param>
/// <param name="Stack">SDK, scaffold and protocol the server is built on (ADR-0013).</param>
/// <param name="ManifestSignature">Compact JWS over the manifest digest from the build pipeline (manifest-signature).</param>
/// <param name="RunbookUrl">Runbook link (MS-O02).</param>
/// <param name="OnCall">On-call rota or contact (MS-O02).</param>
/// <param name="Egress">Destinations the server may reach (MS-11).</param>
/// <param name="Bounds">Per-server limits (MS-F09).</param>
public sealed record McpServerRequest(
    string Name,
    string Endpoint,
    string Version,
    Guid OwnerId,
    string TokenAudience,
    CredentialForwarding Forwarding,
    IReadOnlyList<ToolDto> Tools,
    string? RegistrationCommit,
    DateTimeOffset? MergedAt,
    IReadOnlyList<PromptDto>? Prompts = null,
    IReadOnlyList<ResourceDto>? Resources = null,
    InjectedCredentialDto? InjectedCredential = null,
    ServerStackDto? Stack = null,
    string? ManifestSignature = null,
    string? RunbookUrl = null,
    string? OnCall = null,
    IReadOnlyList<EgressRuleDto>? Egress = null,
    ServerBoundsSpec? Bounds = null);

/// <summary>A destination a server may reach (MS-11).</summary>
/// <param name="Host">Host name.</param>
/// <param name="Port">TCP port.</param>
/// <param name="Cidr">Address range, when known.</param>
public sealed record EgressRuleDto(string Host, int Port, string? Cidr = null);

/// <summary>Per-server limits (MS-F09); each only tightens the gateway's ceiling.</summary>
/// <param name="TimeoutSeconds">Longest call, 1-300 seconds.</param>
/// <param name="MaxResponseBytes">Largest reply, 1 KiB-100 MiB.</param>
/// <param name="MaxItems">Most entries in a result list, 1-10000.</param>
public sealed record ServerBoundsSpec(int? TimeoutSeconds, int? MaxResponseBytes, int? MaxItems);

/// <summary>What a server is built on (ADR-0013).</summary>
/// <param name="SdkName">MCP SDK name.</param>
/// <param name="SdkVersion">SDK version.</param>
/// <param name="ScaffoldVersion">Scaffold or template version.</param>
/// <param name="ProtocolVersion">MCP protocol revision.</param>
public sealed record ServerStackDto(string? SdkName, string? SdkVersion, string? ScaffoldVersion, string? ProtocolVersion);

/// <summary>A server's stack conformance (MS-A03).</summary>
/// <param name="Key">Catalog key.</param>
/// <param name="Status">Catalog status.</param>
/// <param name="Stack">Declared stack.</param>
/// <param name="Result"><c>unevaluated</c>, <c>conforming</c>, <c>legacy</c>, <c>non-conforming</c> or <c>protocol-refused</c>.</param>
/// <param name="Reasons">Why it does not conform.</param>
/// <param name="SunsetOn">Last day a legacy server is admitted.</param>
/// <param name="SignatureKeyId">Trusted key that signed its manifest, if any.</param>
/// <param name="Routable">Whether the effective policy routes it under the current controls.</param>
/// <param name="MissingOperations">Operations fields an active server lacks (<c>runbookUrl</c>, <c>onCall</c>; MS-O02).</param>
public sealed record StackConformanceDto(
    string Key, ServerStatus Status, ServerStackDto? Stack, string Result, IReadOnlyList<string> Reasons, DateOnly? SunsetOn, string? SignatureKeyId, bool Routable,
    IReadOnlyList<string> MissingOperations);

/// <summary>An agent's runtime conformance (AR-A01).</summary>
/// <param name="AgentKey">Agent external key.</param>
/// <param name="Runtime">Declared runtime.</param>
/// <param name="Result"><c>unevaluated</c>, <c>conforming</c>, <c>legacy</c>, <c>non-conforming</c> or <c>protocol-refused</c>.</param>
/// <param name="Reasons">Why it does not conform.</param>
/// <param name="SunsetOn">Last day a legacy agent is admitted.</param>
public sealed record AgentRuntimeConformanceDto(string AgentKey, ServerStackDto? Runtime, string Result, IReadOnlyList<string> Reasons, DateOnly? SunsetOn);

/// <summary>A prompt in a registration request.</summary>
/// <param name="Name">Prompt name.</param>
/// <param name="Description">Description shown to agents.</param>
/// <param name="Arguments">Declared arguments.</param>
/// <param name="DataClasses">Data classes the rendered prompt can contain.</param>
/// <param name="RequiredScope">Minimum scope for token exchange.</param>
/// <param name="AttestationStatus">Attestation state.</param>
/// <param name="InspectionMode">Inspection mode (stricter than the profile default only).</param>
public sealed record PromptDto(
    string Name,
    string? Description,
    IReadOnlyList<PromptArgumentSpec>? Arguments,
    IReadOnlyList<string> DataClasses,
    string? RequiredScope,
    ToolAttestationStatus AttestationStatus,
    ToolInspectionMode? InspectionMode = null);

/// <summary>A prompt argument.</summary>
/// <param name="Name">Argument name.</param>
/// <param name="Description">Description.</param>
/// <param name="Required">Whether the argument is required.</param>
public sealed record PromptArgumentSpec(string Name, string? Description, bool Required);

/// <summary>A resource or resource template in a registration request.</summary>
/// <param name="Name">Resource name (what contracts grant).</param>
/// <param name="Uri">Static URI (exactly one of uri and uriTemplate).</param>
/// <param name="UriTemplate">URI template with simple <c>{name}</c> variables.</param>
/// <param name="Description">Description shown to agents.</param>
/// <param name="MimeType">MIME type.</param>
/// <param name="DataClasses">Data classes the contents can contain.</param>
/// <param name="RequiredScope">Minimum scope for token exchange.</param>
/// <param name="AttestationStatus">Attestation state.</param>
/// <param name="InspectionMode">Inspection mode (stricter than the profile default only).</param>
public sealed record ResourceDto(
    string Name,
    string? Uri,
    string? UriTemplate,
    string? Description,
    string? MimeType,
    IReadOnlyList<string> DataClasses,
    string? RequiredScope,
    ToolAttestationStatus AttestationStatus,
    ToolInspectionMode? InspectionMode = null);

/// <summary>A registered prompt.</summary>
/// <param name="Name">Prompt name.</param>
/// <param name="Description">Description.</param>
/// <param name="Arguments">Arguments.</param>
/// <param name="DataClasses">Data classes.</param>
/// <param name="SensitiveCategories">Categories implied by the data classes.</param>
/// <param name="RequiredScope">Minimum exchange scope.</param>
/// <param name="AttestationStatus">Attestation state.</param>
/// <param name="ManifestHash">Pinned manifest hash.</param>
/// <param name="InspectionMode">Inspection mode, if set.</param>
public sealed record PromptResponse(
    string Name,
    string? Description,
    IReadOnlyList<PromptArgumentSpec> Arguments,
    IReadOnlyList<string> DataClasses,
    IReadOnlyList<string> SensitiveCategories,
    string? RequiredScope,
    ToolAttestationStatus AttestationStatus,
    string ManifestHash,
    ToolInspectionMode? InspectionMode = null);

/// <summary>A registered resource or resource template.</summary>
/// <param name="Name">Resource name.</param>
/// <param name="Uri">Static URI.</param>
/// <param name="UriTemplate">URI template.</param>
/// <param name="Description">Description.</param>
/// <param name="MimeType">MIME type.</param>
/// <param name="DataClasses">Data classes.</param>
/// <param name="SensitiveCategories">Categories implied by the data classes.</param>
/// <param name="RequiredScope">Minimum exchange scope.</param>
/// <param name="AttestationStatus">Attestation state.</param>
/// <param name="ManifestHash">Pinned manifest hash.</param>
/// <param name="InspectionMode">Inspection mode, if set.</param>
public sealed record ResourceResponse(
    string Name,
    string? Uri,
    string? UriTemplate,
    string? Description,
    string? MimeType,
    IReadOnlyList<string> DataClasses,
    IReadOnlyList<string> SensitiveCategories,
    string? RequiredScope,
    ToolAttestationStatus AttestationStatus,
    string ManifestHash,
    ToolInspectionMode? InspectionMode = null);

/// <summary>A registered tool as returned by the API.</summary>
/// <param name="Name">Tool name.</param>
/// <param name="Description">Description.</param>
/// <param name="InputSchema">Canonical input schema JSON.</param>
/// <param name="OutputSchema">Canonical output schema JSON.</param>
/// <param name="DataClasses">Data classes.</param>
/// <param name="SensitiveCategories">Categories implied by the data classes.</param>
/// <param name="RequiredScope">Minimum exchange scope.</param>
/// <param name="AttestationStatus">Attestation state.</param>
/// <param name="ManifestHash">Pinned manifest hash.</param>
/// <param name="InspectionMode">Per-tool inspection mode, if set.</param>
/// <param name="DataClassesWritten">Data classes the tool creates or changes (a subset of the data classes).</param>
/// <param name="Writes">Whether the tool changes state; required while tool-metadata is enforced.</param>
/// <param name="Idempotent">Whether repeating a call has no further effect.</param>
/// <param name="DefaultCallsPerMinute">Rate ceiling when a grant sets none.</param>
public sealed record ToolResponse(
    string Name,
    string Description,
    string InputSchema,
    string? OutputSchema,
    IReadOnlyList<string> DataClasses,
    IReadOnlyList<string> SensitiveCategories,
    string? RequiredScope,
    ToolAttestationStatus AttestationStatus,
    string ManifestHash,
    ToolInspectionMode? InspectionMode = null,
    IReadOnlyList<string>? DataClassesWritten = null,
    bool? Writes = null,
    bool? Idempotent = null,
    int? DefaultCallsPerMinute = null);

/// <summary>A passthrough forwarding exception.</summary>
/// <param name="ApproverId">Approver.</param>
/// <param name="Reason">Justification.</param>
/// <param name="GrantedAt">Grant time.</param>
/// <param name="ExpiresAt">Expiry.</param>
public sealed record ForwardingExceptionDto(string ApproverId, string Reason, DateTimeOffset GrantedAt, DateTimeOffset ExpiresAt);

/// <summary>Request to grant a passthrough exception.</summary>
/// <param name="Reason">Justification.</param>
/// <param name="ExpiresAt">Expiry (bounded by policy).</param>
public sealed record ForwardingExceptionRequest(string Reason, DateTimeOffset ExpiresAt);

/// <summary>An MCP server as returned by the API.</summary>
/// <param name="Id">Server id.</param>
/// <param name="Key">Catalog key.</param>
/// <param name="Name">Display name.</param>
/// <param name="Endpoint">Endpoint.</param>
/// <param name="Version">Version.</param>
/// <param name="OwnerId">Owner.</param>
/// <param name="TokenAudience">Token audience.</param>
/// <param name="Forwarding">Forwarding strategy.</param>
/// <param name="ForwardingException">Passthrough exception, if any.</param>
/// <param name="Status">Status.</param>
/// <param name="HandlesRegulatedData">Whether any tool touches a regulated category.</param>
/// <param name="Tools">Tools.</param>
/// <param name="RegistrationCommit">Registering commit.</param>
/// <param name="MergedAt">Merge time.</param>
/// <param name="Prompts">Prompts.</param>
/// <param name="Resources">Resources and resource templates.</param>
/// <param name="InjectedCredential">Injected-credential reference (gateway-injected forwarding only).</param>
/// <param name="ActivatedAt">Activation time.</param>
/// <param name="CreatedAt">Creation time.</param>
/// <param name="UpdatedAt">Last change time.</param>
/// <param name="Stack">Declared stack (ADR-0013).</param>
/// <param name="SignatureKeyId">Trusted key that verified the manifest signature, if any (manifest-signature).</param>
/// <param name="ManifestDigest">Digest of the registered manifest a build pipeline signs (manifest-signature).</param>
/// <param name="RunbookUrl">Runbook link.</param>
/// <param name="OnCall">On-call rota or contact.</param>
/// <param name="Egress">Declared egress.</param>
/// <param name="Bounds">Per-server limits.</param>
public sealed record McpServerResponse(
    Guid Id,
    string Key,
    string Name,
    string Endpoint,
    string Version,
    Guid OwnerId,
    string TokenAudience,
    CredentialForwarding Forwarding,
    ForwardingExceptionDto? ForwardingException,
    ServerStatus Status,
    bool HandlesRegulatedData,
    IReadOnlyList<ToolResponse> Tools,
    string? RegistrationCommit,
    DateTimeOffset? MergedAt,
    DateTimeOffset? ActivatedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<PromptResponse>? Prompts = null,
    IReadOnlyList<ResourceResponse>? Resources = null,
    InjectedCredentialDto? InjectedCredential = null,
    ServerStackDto? Stack = null,
    string? SignatureKeyId = null,
    string? ManifestDigest = null,
    string? RunbookUrl = null,
    string? OnCall = null,
    IReadOnlyList<EgressRuleDto>? Egress = null,
    ServerBoundsSpec? Bounds = null);
