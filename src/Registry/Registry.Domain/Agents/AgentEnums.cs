namespace Registry.Domain.Agents;

/// <summary>
/// Lifecycle states of an agent registration.
/// </summary>
public enum LifecycleState
{
    /// <summary>Registered but not yet approved; material fields may change.</summary>
    Draft,

    /// <summary>Risk assessment approved and vendor agreements verified; not yet serving traffic.</summary>
    Approved,

    /// <summary>Attested and permitted to call tools through the gateway.</summary>
    Active,

    /// <summary>Temporarily blocked; may be reinstated after the activation guards pass again.</summary>
    Suspended,

    /// <summary>
    /// Being retired (LC-02): denied at once, contracts revoked and identities disabled; waits here until every
    /// credential revocation is confirmed.
    /// </summary>
    Retiring,

    /// <summary>Permanently decommissioned; terminal.</summary>
    Retired,
}

/// <summary>
/// Agent classification (per agent-class): who builds and operates the agent. Assigned by <see cref="CreatedVia"/> through
/// <see cref="AgentClassRules"/>.
/// </summary>
public enum AgentClass
{
    /// <summary>Built for a single application or product team.</summary>
    Application,

    /// <summary>Shared enterprise-wide agent.</summary>
    Enterprise,
}

/// <summary>
/// How the agent was created, which determines its class and onboarding path.
/// </summary>
public enum CreatedVia
{
    /// <summary>Built through the engineering pipeline with full SDLC controls.</summary>
    EngineeringPipeline,

    /// <summary>Built on a low-code platform.</summary>
    LowCode,
}

/// <summary>
/// Deployment environment of an agent identity.
/// </summary>
public enum EnvironmentType
{
    /// <summary>Development.</summary>
    Dev,

    /// <summary>Pre-production staging.</summary>
    Staging,

    /// <summary>Production.</summary>
    Prod,
}

/// <summary>
/// State of one environment's identity, independent of the agent's lifecycle (ADR-0012 decision 2).
/// </summary>
public enum IdentityState
{
    /// <summary>May act.</summary>
    Active,

    /// <summary>Temporarily refused (e.g. investigation, missing sponsor).</summary>
    Suspended,

    /// <summary>Permanently refused (retirement, compromise).</summary>
    Disabled,
}

/// <summary>
/// What an agent identity authenticates with.
/// </summary>
public enum CredentialKind
{
    /// <summary>Federated or managed identity: no stored secret.</summary>
    Federated,

    /// <summary>A client certificate.</summary>
    Certificate,

    /// <summary>A client secret.</summary>
    Secret,
}
