namespace Registry.Contracts.Agents;

/// <summary>Lifecycle states of an agent registration (serialized kebab-case, e.g. <c>draft</c>).</summary>
public enum LifecycleState
{
    /// <summary>Registered, not yet approved.</summary>
    Draft,

    /// <summary>Approved, not yet serving traffic.</summary>
    Approved,

    /// <summary>Permitted to call tools.</summary>
    Active,

    /// <summary>Temporarily blocked.</summary>
    Suspended,

    /// <summary>Being retired: denied, waiting for credential revocations to be confirmed.</summary>
    Retiring,

    /// <summary>Permanently decommissioned.</summary>
    Retired,
}

/// <summary>Agent classification.</summary>
public enum AgentClass
{
    /// <summary>Single application or product team.</summary>
    Application,

    /// <summary>Shared enterprise-wide agent.</summary>
    Enterprise,
}

/// <summary>How the agent was created (serialized as <c>engineering-pipeline</c> / <c>low-code</c>).</summary>
public enum CreatedVia
{
    /// <summary>Engineering pipeline.</summary>
    EngineeringPipeline,

    /// <summary>Low-code platform.</summary>
    LowCode,
}

/// <summary>Deployment environment of an agent identity.</summary>
public enum EnvironmentType
{
    /// <summary>Development.</summary>
    Dev,

    /// <summary>Pre-production staging.</summary>
    Staging,

    /// <summary>Production.</summary>
    Prod,
}

/// <summary>State of one environment's identity.</summary>
public enum IdentityState
{
    /// <summary>May act.</summary>
    Active,

    /// <summary>Temporarily refused.</summary>
    Suspended,

    /// <summary>Permanently refused.</summary>
    Disabled,
}

/// <summary>What an agent identity authenticates with.</summary>
public enum CredentialKind
{
    /// <summary>Federated or managed identity.</summary>
    Federated,

    /// <summary>Client certificate.</summary>
    Certificate,

    /// <summary>Client secret.</summary>
    Secret,
}
