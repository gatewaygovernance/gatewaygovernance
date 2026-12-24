namespace Platform.Controls.Catalog;

/// <summary>
/// Keys of built-in protections: always on, with no entry in a controls file. Compliance profiles cite them.
/// </summary>
public static class ProtectionKeys
{
    /// <summary>An operator can throttle, suspend or deny one agent.</summary>
    public const string AgentEnforcementLevels = "agent-enforcement-levels";

    /// <summary>Every call produces one audit record.</summary>
    public const string CallAudit = "call-audit";

    /// <summary>The gateway's own credentials are inventoried and protected.</summary>
    public const string CredentialProtection = "credential-protection";

    /// <summary>A request cannot run under another agent's session.</summary>
    public const string SessionBinding = "session-binding";

    /// <summary>Someone verified the agent's identity, and the record says who and until when.</summary>
    public const string IdentityAttestation = "identity-attestation";

    /// <summary>The registry's audit trail is append-only and hash-chained.</summary>
    public const string RegistryAuditTrail = "registry-audit-trail";

    /// <summary>Registry audit records are exported and kept.</summary>
    public const string RegistryAuditRetention = "registry-audit-retention";
}
