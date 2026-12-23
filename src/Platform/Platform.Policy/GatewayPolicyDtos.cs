namespace Platform.Policy;

/// <summary>
/// Everything a gateway needs to enforce one agent identity (MG-I01, RG-02): who the agent is, whether it may act at
/// all, what its enforceable contract grants, and the pinned catalog entries those grants reference. Gateways cache
/// this and never keep their own allowlists.
/// </summary>
/// <param name="AgentId">Agent id.</param>
/// <param name="ExternalKey">Agent external key.</param>
/// <param name="AgentName">Agent display name.</param>
/// <param name="LifecycleState">Agent lifecycle state; only <c>active</c> agents receive grants.</param>
/// <param name="Environment">Environment of the matched identity principal (prod, staging, dev).</param>
/// <param name="PrincipalId">The identity principal the policy was resolved for.</param>
/// <param name="SponsorId">Sponsor (for alerts).</param>
/// <param name="ContractId">Enforceable contract id, or <c>null</c> when none (default deny).</param>
/// <param name="ContractVersion">Enforceable contract version.</param>
/// <param name="AgentCallsPerMinute">Agent-wide rate ceiling from the contract.</param>
/// <param name="Grants">Grants (empty unless the agent is active and has an enforceable contract).</param>
/// <param name="Servers">Routable servers referenced by the grants.</param>
/// <param name="Compliance">Composed compliance settings the gateway enforces for this agent (inspection, audit).</param>
/// <param name="ShadowUntil">End of the contract's migration shadow period, if any (plan item 7.2).</param>
/// <param name="ControlFloors">Lowest mode per control key the gateway may use for this agent (ADR-0011 decision 5; e.g. a high-risk agent kept at <c>enforce</c>). Floors only ever raise a control.</param>
/// <param name="IdentityState">State of the matched identity in its environment (<c>active</c>, <c>suspended</c>, <c>disabled</c>; ADR-0012). <c>null</c> from a source that does not track it.</param>
/// <param name="RiskTier">The agent's risk tier (1-4, ADR-0012); its floors are in <paramref name="ControlFloors"/>. <c>null</c> from a source without tiers.</param>
/// <param name="Budgets">Spend and usage ceilings from the contract (ADR-0016); the LLM gateway enforces them.</param>
/// <param name="Escalation">The agent's alert routes by severity (ADR-0016 decision 3); the sponsor is the fallback.</param>
/// <param name="Personas">What each granted persona requires of the subject token (persona-assurance). <c>null</c> from a source without persona records.</param>
/// <param name="TierRequirements">Write approval and session limit the agent's tier requires (ADR-0012 decision 6); <c>null</c> when none.</param>
/// <param name="Handoff">Handoff routes per persona from the contract (ADR-0021); <c>null</c> when the contract declares none.</param>
/// <param name="IdentityProvider">
/// The identity provider registered as vouching for the matched principal (ADR-0012). An enforcement point refuses an
/// actor token from any other provider, so a principal id minted by a second trusted provider cannot take over the
/// agent. <c>null</c> when the registry records none; enforcement points then accept the principal only when one
/// provider is trusted for agents.
/// </param>
public sealed record EffectivePolicyDto(
    Guid AgentId,
    string ExternalKey,
    string AgentName,
    string LifecycleState,
    string Environment,
    string PrincipalId,
    Guid SponsorId,
    Guid? ContractId,
    int? ContractVersion,
    int? AgentCallsPerMinute,
    IReadOnlyList<PolicyGrantDto> Grants,
    IReadOnlyList<CatalogServerDto> Servers,
    ComplianceSettingsDto? Compliance = null,
    DateTimeOffset? ShadowUntil = null,
    IReadOnlyDictionary<string, string>? ControlFloors = null,
    string? IdentityState = null,
    int? RiskTier = null,
    IReadOnlyList<PolicyBudgetDto>? Budgets = null,
    IReadOnlyList<PolicyEscalationRouteDto>? Escalation = null,
    IReadOnlyList<PolicyPersonaDto>? Personas = null,
    PolicyTierRequirementsDto? TierRequirements = null,
    IReadOnlyList<PolicyHandoffRouteDto>? Handoff = null,
    string? IdentityProvider = null);

/// <summary>
/// What an agent reads about itself from the registry (<c>GET /v1/self/handoff</c>, ADR-0021): its handoff routes from
/// its enforceable contract, and its risk tier. Empty routes when it has no enforceable contract.
/// </summary>
/// <param name="AgentKey">Agent external key.</param>
/// <param name="RiskTier">Risk tier, if assessed.</param>
/// <param name="Routes">Handoff routes.</param>
public sealed record AgentHandoffTermsDto(string AgentKey, int? RiskTier, IReadOnlyList<PolicyHandoffRouteDto> Routes);

/// <summary>Where the agent hands one persona's tasks to a person (ADR-0021): the approved contract term.</summary>
/// <param name="Persona">Persona.</param>
/// <param name="Role">Receiving role.</param>
/// <param name="Channel">Channel name, resolved by the agent's deployment.</param>
/// <param name="AckMinutes">Acknowledgement SLA in minutes.</param>
/// <param name="Fallback"><c>hold</c> or <c>close</c>.</param>
/// <param name="TranscriptAllowed">Whether the raw transcript may be sent.</param>
/// <param name="RealTime">Whether the role is a person reachable in real time.</param>
public sealed record PolicyHandoffRouteDto(string Persona, string Role, string Channel, int AckMinutes, string Fallback, bool TranscriptAllowed, bool RealTime);

/// <summary>What the agent's risk tier requires of the gateways beyond control floors (ADR-0012 decision 6).</summary>
/// <param name="RequireHumanApprovalForWrites">Every call to a writing tool needs an approval token from the person (MCP gateway).</param>
/// <param name="MaxSessionMinutes">Longest an MCP session, or the person's authentication, may last; <c>null</c> for no limit.</param>
public sealed record PolicyTierRequirementsDto(bool RequireHumanApprovalForWrites, int? MaxSessionMinutes);

/// <summary>What a granted persona requires of the subject token (persona-assurance, ADR-0012 decision 1).</summary>
/// <param name="Id">Persona id.</param>
/// <param name="IdentityProvider">Gateway identity provider the persona's tokens must come from, or <c>null</c> for any trusted one.</param>
/// <param name="MinimumAal">Lowest authenticator assurance level (NIST SP 800-63B) accepted.</param>
/// <param name="MinimumIal">Lowest identity assurance level accepted, or <c>null</c>: set for external personas that reach regulated data.</param>
/// <param name="Audience"><c>internal</c> or <c>external</c>; external-persona calls are always sampled (OB-O02).</param>
public sealed record PolicyPersonaDto(string Id, string? IdentityProvider, int MinimumAal, int? MinimumIal, string Audience = PolicyPersonaDto.Internal)
{
    /// <summary>The organisation's own workforce.</summary>
    public const string Internal = "internal";

    /// <summary>Customers, members, patients or partners.</summary>
    public const string External = "external";
}

/// <summary>Where an agent's alerts of one severity go (ADR-0016 decision 3, CP-O04).</summary>
/// <param name="Severity"><c>info</c>, <c>warn</c> or <c>critical</c>.</param>
/// <param name="Role">Receiving role or team.</param>
/// <param name="Channel">Delivery channel (pager service, queue, mailbox).</param>
/// <param name="AckSlaMinutes">Minutes within which the alert must be acknowledged.</param>
public sealed record PolicyEscalationRouteDto(string Severity, string Role, string Channel, int AckSlaMinutes);

/// <summary>A spend or usage ceiling from the agent's contract (ADR-0016 decision 6), enforced by the LLM gateway.</summary>
/// <param name="Persona">Persona, or <c>null</c> for the whole agent.</param>
/// <param name="TokensPerDay">Model tokens per UTC day.</param>
/// <param name="SpendPerMonth">Spend per calendar month.</param>
/// <param name="Currency">ISO 4217 currency of the spend limit.</param>
public sealed record PolicyBudgetDto(string? Persona, long? TokensPerDay, decimal? SpendPerMonth, string? Currency);

/// <summary>A grant in an effective policy.</summary>
/// <param name="Persona">Persona.</param>
/// <param name="ServerKey">Server key.</param>
/// <param name="ToolName">Name of the granted capability (tool, prompt or resource; see <paramref name="Kind"/>).</param>
/// <param name="DataClasses">Granted data classes.</param>
/// <param name="CallsPerMinute">Per-capability ceiling.</param>
/// <param name="BreakGlass">Whether the grant is emergency (break-glass) access; every use is flagged and alerted.</param>
/// <param name="ExpiresAt">Hard expiry the gateway enforces itself (break-glass grants), independent of caching.</param>
/// <param name="Kind">Capability kind (<see cref="CapabilityKinds"/>); <c>tool</c> when absent.</param>
/// <param name="CaptureContent">Whether telemetry may record this grant's content (OB-S01); off unless the contract says so.</param>
public sealed record PolicyGrantDto(
    string Persona,
    string ServerKey,
    string ToolName,
    IReadOnlyList<string> DataClasses,
    int? CallsPerMinute,
    bool BreakGlass = false,
    DateTimeOffset? ExpiresAt = null,
    string Kind = CapabilityKinds.Tool,
    bool CaptureContent = false);

/// <summary>
/// Credential forwarding strategy names as they appear in the gateway catalog view (ADR-0002, ID-07).
/// </summary>
public static class CredentialForwardingNames
{
    /// <summary>RFC 8693 exchange for a server-audience token.</summary>
    public const string TokenExchange = "token-exchange";

    /// <summary>Both caller tokens forwarded unchanged over mTLS.</summary>
    public const string PassthroughMtls = "passthrough-mtls";

    /// <summary>A third-party credential held by the gateway is injected; caller tokens are not forwarded.</summary>
    public const string GatewayInjected = "gateway-injected";
}

/// <summary>
/// What a gateway needs to inject a third-party credential (ID-07): where the secret is and how to send it. The value
/// itself is read from the gateway's secret store at call time and never travels in a policy.
/// </summary>
/// <param name="SecretRef">Name of the secret in the gateway's mounted secret store.</param>
/// <param name="HeaderName">Header the credential is sent in.</param>
/// <param name="Scheme">Optional scheme prefix (e.g. <c>Bearer</c>).</param>
public sealed record GatewayInjectedCredentialDto(string SecretRef, string HeaderName, string? Scheme);

/// <summary>
/// Environment names as they appear in effective policies.
/// </summary>
public static class PolicyEnvironments
{
    /// <summary>Production: the only environment whose identities may reach regulated data (nonprod-data).</summary>
    public const string Production = "prod";
}

/// <summary>
/// Kinds of MCP server capability the platform governs. Each is registered, pinned, granted per persona and data class,
/// inspected and audited the same way.
/// </summary>
public static class CapabilityKinds
{
    /// <summary>A tool (<c>tools/call</c>).</summary>
    public const string Tool = "tool";

    /// <summary>A prompt (<c>prompts/get</c>).</summary>
    public const string Prompt = "prompt";

    /// <summary>A resource or resource template (<c>resources/read</c>).</summary>
    public const string Resource = "resource";
}

/// <summary>
/// What every catalog capability carries for governance, whatever its kind.
/// </summary>
public interface ICatalogCapabilityDto
{
    /// <summary>Capability name on its server.</summary>
    string Name { get; }

    /// <summary>Data classes the capability returns or acts on.</summary>
    IReadOnlyList<string> DataClasses { get; }

    /// <summary>Sensitive categories implied by the data classes.</summary>
    IReadOnlyList<string> SensitiveCategories { get; }

    /// <summary>Minimum exchange scope.</summary>
    string? RequiredScope { get; }

    /// <summary>Whether the capability is attested (non-attested capabilities must not be exposed).</summary>
    bool Attested { get; }

    /// <summary>Pinned manifest hash.</summary>
    string ManifestHash { get; }

    /// <summary>Per-capability inspection mode (the stricter of this and the profile default applies).</summary>
    string? InspectionMode { get; }
}

/// <summary>A routable server as seen by gateways.</summary>
/// <param name="Key">Server key (tool namespace).</param>
/// <param name="Name">Display name.</param>
/// <param name="Endpoint">Endpoint.</param>
/// <param name="Version">Version.</param>
/// <param name="TokenAudience">Audience for token exchange / validation at the server.</param>
/// <param name="CredentialForwarding">Forwarding strategy (<see cref="CredentialForwardingNames"/>).</param>
/// <param name="HandlesRegulatedData">Whether any capability touches regulated data.</param>
/// <param name="Tools">Tools with pinned manifest hashes.</param>
/// <param name="Prompts">Prompts with pinned manifest hashes (absent from older registries).</param>
/// <param name="Resources">Resources and resource templates with pinned manifest hashes (absent from older registries).</param>
/// <param name="InjectedCredential">Credential to inject (<c>gateway-injected</c> forwarding only).</param>
/// <param name="Bounds">Per-server limits (MS-F09); each applies only up to the gateway's own ceiling.</param>
public sealed record CatalogServerDto(
    string Key,
    string Name,
    string Endpoint,
    string Version,
    string TokenAudience,
    string CredentialForwarding,
    bool HandlesRegulatedData,
    IReadOnlyList<CatalogToolDto> Tools,
    IReadOnlyList<CatalogPromptDto>? Prompts = null,
    IReadOnlyList<CatalogResourceDto>? Resources = null,
    GatewayInjectedCredentialDto? InjectedCredential = null,
    ServerBoundsDto? Bounds = null)
{
    /// <summary>Prompts (never <c>null</c>).</summary>
    public IReadOnlyList<CatalogPromptDto> PromptList => Prompts ?? [];

    /// <summary>Resources and templates (never <c>null</c>).</summary>
    public IReadOnlyList<CatalogResourceDto> ResourceList => Resources ?? [];

    /// <summary>
    /// Finds a capability by kind and name.
    /// </summary>
    /// <param name="kind">Capability kind (<see cref="CapabilityKinds"/>).</param>
    /// <param name="name">Capability name.</param>
    /// <returns>The capability, or <c>null</c>.</returns>
    public ICatalogCapabilityDto? Find(string kind, string name) => kind switch
    {
        CapabilityKinds.Tool => Tools.FirstOrDefault(t => t.Name == name),
        CapabilityKinds.Prompt => PromptList.FirstOrDefault(p => p.Name == name),
        CapabilityKinds.Resource => ResourceList.FirstOrDefault(r => r.Name == name),
        _ => null,
    };

    /// <summary>
    /// Every capability of a kind.
    /// </summary>
    /// <param name="kind">Capability kind.</param>
    /// <returns>The capabilities.</returns>
    public IEnumerable<ICatalogCapabilityDto> OfKind(string kind) => kind switch
    {
        CapabilityKinds.Tool => Tools,
        CapabilityKinds.Prompt => PromptList,
        CapabilityKinds.Resource => ResourceList,
        _ => [],
    };
}

/// <summary>Per-server limits (MS-F09, ADR-0013 decision 6).</summary>
/// <param name="TimeoutSeconds">Longest call.</param>
/// <param name="MaxResponseBytes">Largest reply.</param>
/// <param name="MaxItems">Most entries in a reply's result list (content, tools, prompts, resources).</param>
public sealed record ServerBoundsDto(int? TimeoutSeconds, int? MaxResponseBytes, int? MaxItems);

/// <summary>A tool as seen by gateways.</summary>
/// <param name="Name">Tool name.</param>
/// <param name="Description">Description.</param>
/// <param name="InputSchema">Canonical input schema JSON.</param>
/// <param name="OutputSchema">Canonical output schema JSON.</param>
/// <param name="DataClasses">Data classes.</param>
/// <param name="SensitiveCategories">Sensitive categories.</param>
/// <param name="RequiredScope">Minimum exchange scope.</param>
/// <param name="Attested">Whether the tool is attested (non-attested tools must not be exposed).</param>
/// <param name="ManifestHash">Pinned manifest hash.</param>
/// <param name="InspectionMode">Per-tool inspection mode (<c>sample</c>, <c>flag</c>, <c>redact</c>, <c>block</c>); the gateway applies the stricter of this and the profile default.</param>
/// <param name="Writes">Whether the tool changes state; <c>null</c> when undeclared, which counts as a non-idempotent write.</param>
/// <param name="Idempotent">Whether repeating a call has no further effect.</param>
/// <param name="DataClassesWritten">Data classes the tool creates or changes.</param>
public sealed record CatalogToolDto(
    string Name,
    string Description,
    string InputSchema,
    string? OutputSchema,
    IReadOnlyList<string> DataClasses,
    IReadOnlyList<string> SensitiveCategories,
    string? RequiredScope,
    bool Attested,
    string ManifestHash,
    string? InspectionMode = null,
    bool? Writes = null,
    bool? Idempotent = null,
    IReadOnlyList<string>? DataClassesWritten = null) : ICatalogCapabilityDto;

/// <summary>A prompt as seen by gateways.</summary>
/// <param name="Name">Prompt name.</param>
/// <param name="Description">Description.</param>
/// <param name="Arguments">Declared arguments (all string-valued, per MCP).</param>
/// <param name="DataClasses">Data classes the rendered prompt can contain.</param>
/// <param name="SensitiveCategories">Sensitive categories.</param>
/// <param name="RequiredScope">Minimum exchange scope.</param>
/// <param name="Attested">Whether the prompt is attested.</param>
/// <param name="ManifestHash">Pinned manifest hash.</param>
/// <param name="InspectionMode">Per-prompt inspection mode.</param>
public sealed record CatalogPromptDto(
    string Name,
    string? Description,
    IReadOnlyList<PromptArgumentDto> Arguments,
    IReadOnlyList<string> DataClasses,
    IReadOnlyList<string> SensitiveCategories,
    string? RequiredScope,
    bool Attested,
    string ManifestHash,
    string? InspectionMode = null) : ICatalogCapabilityDto;

/// <summary>A declared prompt argument.</summary>
/// <param name="Name">Argument name.</param>
/// <param name="Description">Description.</param>
/// <param name="Required">Whether the argument is required.</param>
public sealed record PromptArgumentDto(string Name, string? Description, bool Required);

/// <summary>
/// A resource as seen by gateways: either one static URI or a URI template whose <c>{name}</c> variables each match one
/// path segment.
/// </summary>
/// <param name="Name">Resource name (the capability granted and audited; URIs are never audited).</param>
/// <param name="Uri">Static URI, when the resource is a single document.</param>
/// <param name="UriTemplate">URI template, when the resource is a family of documents.</param>
/// <param name="Description">Description.</param>
/// <param name="MimeType">MIME type.</param>
/// <param name="DataClasses">Data classes the resource contents can contain.</param>
/// <param name="SensitiveCategories">Sensitive categories.</param>
/// <param name="RequiredScope">Minimum exchange scope.</param>
/// <param name="Attested">Whether the resource is attested.</param>
/// <param name="ManifestHash">Pinned manifest hash.</param>
/// <param name="InspectionMode">Per-resource inspection mode.</param>
public sealed record CatalogResourceDto(
    string Name,
    string? Uri,
    string? UriTemplate,
    string? Description,
    string? MimeType,
    IReadOnlyList<string> DataClasses,
    IReadOnlyList<string> SensitiveCategories,
    string? RequiredScope,
    bool Attested,
    string ManifestHash,
    string? InspectionMode = null) : ICatalogCapabilityDto;

/// <summary>
/// The active compliance profiles' rules that gateways enforce (composed strictest-wins by the registry), so gateways
/// never encode regulation themselves (ADR-0005).
/// </summary>
/// <param name="ProfileIds">Active profile ids (recorded on every audit event).</param>
/// <param name="Detectors">Detector packs to run on tool results.</param>
/// <param name="AuditRequiredFields">Audit fields the profiles require on every event.</param>
/// <param name="RetentionYears">Effective audit retention in years.</param>
/// <param name="ImmutableRetention">Whether audit storage must be write-once.</param>
/// <param name="RegulatedCategories">Sensitive categories regulated under the active profiles; only production identities may reach them (nonprod-data).</param>
/// <param name="ContentCaptureForbidden">Whether an active profile forbids capturing model prompts and completions (ADR-0017 decision 8).</param>
public sealed record ComplianceSettingsDto(
    IReadOnlyList<string> ProfileIds,
    IReadOnlyList<DetectorRuleDto> Detectors,
    IReadOnlyList<string> AuditRequiredFields,
    int RetentionYears,
    bool ImmutableRetention,
    IReadOnlyList<string>? RegulatedCategories = null,
    bool ContentCaptureForbidden = false);

/// <summary>
/// A detector pack the gateway runs, with its mode and how its findings map to data classes. A finding whose data
/// classes are not all granted to the caller's persona is a leak; an unmapped finding kind is always a leak.
/// </summary>
/// <param name="Pack">Detector pack id.</param>
/// <param name="Mode">Default mode (<c>sample</c>, <c>flag</c>, <c>redact</c>, <c>block</c>).</param>
/// <param name="Findings">Finding kind to the data classes it represents.</param>
public sealed record DetectorRuleDto(string Pack, string Mode, IReadOnlyDictionary<string, IReadOnlyList<string>> Findings);
