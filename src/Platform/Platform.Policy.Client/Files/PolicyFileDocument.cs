using Platform.Policy;

namespace Platform.Policy.Client.Files;

/// <summary>
/// A static policy file for a gateway deployed without the AI Registry (ADR-0011 decision 4,
/// <c>Integrations:Policy: file</c>). The catalog and compliance settings are written once and shared; each agent
/// lists its grants, and is compiled into the same <see cref="EffectivePolicyDto"/> the registry would serve.
/// </summary>
/// <param name="Servers">Catalog of MCP servers the grants reference.</param>
/// <param name="Compliance">Compliance settings applied to every agent, if any.</param>
/// <param name="Agents">Agent identities and their grants.</param>
public sealed record PolicyFileDocument(
    IReadOnlyList<CatalogServerDto>? Servers,
    ComplianceSettingsDto? Compliance,
    IReadOnlyList<PolicyFileAgent>? Agents);

/// <summary>
/// One agent identity in a policy file.
/// </summary>
/// <param name="ExternalKey">Stable agent key (also the target name for per-agent control overrides).</param>
/// <param name="Name">Display name; defaults to the key.</param>
/// <param name="PrincipalId">Identity principal the agent's actor tokens carry.</param>
/// <param name="Environment">Environment of that principal (<c>prod</c>, <c>staging</c>, <c>dev</c>).</param>
/// <param name="LifecycleState">Lifecycle state; defaults to <c>active</c>.</param>
/// <param name="AgentId">Agent id for audit; derived from the key when omitted.</param>
/// <param name="SponsorId">Sponsor id for alerts, if any.</param>
/// <param name="AgentCallsPerMinute">Agent-wide rate ceiling.</param>
/// <param name="Grants">What the agent may use, per persona.</param>
/// <param name="RiskTier">Agent risk tier.</param>
/// <param name="Budgets">Contract budgets (LLM gateway).</param>
/// <param name="Escalation">Alert routes by severity.</param>
/// <param name="Models">Models the agent may route to (LLM gateway).</param>
/// <param name="ShadowUntil">End of a shadow period, if the agent is being migrated.</param>
public sealed record PolicyFileAgent(
    string? ExternalKey,
    string? Name,
    string? PrincipalId,
    string? Environment,
    string? LifecycleState,
    Guid? AgentId,
    Guid? SponsorId,
    int? AgentCallsPerMinute,
    IReadOnlyList<PolicyGrantDto>? Grants,
    DateTimeOffset? ShadowUntil,
    int? RiskTier = null,
    IReadOnlyList<PolicyBudgetDto>? Budgets = null,
    IReadOnlyList<PolicyEscalationRouteDto>? Escalation = null,
    IReadOnlyList<PolicyFileModel>? Models = null);

/// <summary>
/// A model an agent in a policy file may route to through the LLM gateway, standing in for the registry's allowlist
/// (ADR-0017 decision 11).
/// </summary>
/// <param name="Key">Catalog key, as named in the provider bindings.</param>
/// <param name="Versions">Approved versions.</param>
/// <param name="DataClasses">Data classes the model is approved for (data-model-fit).</param>
/// <param name="ModelId">The approved provider model id; only bindings that call it are used (LG-02).</param>
public sealed record PolicyFileModel(string? Key, IReadOnlyList<string>? Versions, IReadOnlyList<string>? DataClasses, string? ModelId = null);

/// <summary>
/// A compiled policy file.
/// </summary>
/// <param name="Policies">Effective policies by principal id.</param>
/// <param name="Models">Model allowlists by principal id.</param>
public sealed record CompiledPolicyFile(IReadOnlyDictionary<string, EffectivePolicyDto> Policies, IReadOnlyDictionary<string, ModelAllowlist> Models);
