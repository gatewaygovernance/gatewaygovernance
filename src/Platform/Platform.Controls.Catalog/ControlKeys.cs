namespace Platform.Controls.Catalog;

/// <summary>
/// Keys of the switchable controls, shared by every component that implements them.
/// </summary>
public static class ControlKeys
{
    /// <summary>Tokens carry the scopes their identity provider must grant.</summary>
    public const string TokenScopes = "token-scopes";

    /// <summary>A person meets their persona's identity provider and assurance levels.</summary>
    public const string PersonaAssurance = "persona-assurance";

    /// <summary>Sessions and the person's authentication last no longer than the agent's tier allows.</summary>
    public const string SessionLimit = "session-limit";

    /// <summary>High-tier agents call models with a workload identity, not a key.</summary>
    public const string WorkloadIdentity = "workload-identity";

    /// <summary>People prove MFA for administrative changes.</summary>
    public const string AdminMfa = "admin-mfa";

    /// <summary>Tokens carry no sensitive data in their claims.</summary>
    public const string TokenClaimScreening = "token-claim-screening";

    /// <summary>A capability or model the agent was not granted is refused (default deny).</summary>
    public const string ContractAuthorization = "contract-authorization";

    /// <summary>What a server advertises matches the pinned manifest.</summary>
    public const string ManifestPinning = "manifest-pinning";

    /// <summary>Writing tools need the person's approval at tiers that require it.</summary>
    public const string WriteApproval = "write-approval";

    /// <summary>The gateway authenticates to MCP servers with its client certificate.</summary>
    public const string BackendMutualTls = "backend-mtls";

    /// <summary>Tools declare whether they write, their scope and their data classes.</summary>
    public const string ToolMetadata = "tool-metadata";

    /// <summary>Server manifests are signed by a trusted build key.</summary>
    public const string ManifestSignature = "manifest-signature";

    /// <summary>Servers are built on the approved stack.</summary>
    public const string ApprovedServerStack = "approved-server-stack";

    /// <summary>Detected data goes only to a model cleared for its class.</summary>
    public const string DataModelFit = "data-model-fit";

    /// <summary>Provider-hosted tools and provider-side state are refused.</summary>
    public const string ProviderHostedFeatures = "provider-hosted-features";

    /// <summary>Content the guardrail cannot read is refused.</summary>
    public const string UninspectableContent = "uninspectable-content";

    /// <summary>Token and spend budgets per agent.</summary>
    public const string Budgets = "budgets";

    /// <summary>Rate ceilings on tools and models.</summary>
    public const string RateLimits = "rate-limits";

    /// <summary>Prompts are inspected for sensitive data and injection.</summary>
    public const string PromptInspection = "prompt-inspection";

    /// <summary>Model answers are inspected before release.</summary>
    public const string CompletionInspection = "completion-inspection";

    /// <summary>Tool, prompt and resource results are inspected.</summary>
    public const string ResultInspection = "result-inspection";

    /// <summary>Harmful answers are withheld.</summary>
    public const string ContentSafety = "content-safety";

    /// <summary>No regulated data outside production.</summary>
    public const string NonProductionData = "nonprod-data";

    /// <summary>An agent's class follows how it was created.</summary>
    public const string AgentClass = "agent-class";

    /// <summary>Enterprise agents stay inside what their class allows.</summary>
    public const string ClassLimits = "class-limits";

    /// <summary>An identity whose directory principal contradicts the registry is suspended.</summary>
    public const string DirectoryReconciliation = "directory-reconciliation";

    /// <summary>Configuration changes only through the pipeline.</summary>
    public const string PipelineOnlyConfig = "pipeline-only-config";

    /// <summary>Agents are built on an approved SDK.</summary>
    public const string ApprovedAgentStack = "approved-agent-stack";
}
