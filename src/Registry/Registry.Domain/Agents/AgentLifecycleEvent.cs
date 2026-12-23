using Registry.Domain.Common;

namespace Registry.Domain.Agents;

/// <summary>
/// A lifecycle event for an agent (ID-I03, AU-01, ADR-0012 decision 10). Each one is recorded in the chained audit
/// trail under its <see cref="Kind"/>, which the audit export forwards to the SIEM, and published on
/// <c>agent-lifecycle</c>.
/// </summary>
/// <param name="AgentId">Agent.</param>
/// <param name="Kind">One of <see cref="AgentLifecycleKinds"/>.</param>
/// <param name="Detail">What happened, for people reading the trail.</param>
/// <param name="OccurredAt">When.</param>
public sealed record AgentLifecycleEvent(Guid AgentId, string Kind, string Detail, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>
/// Lifecycle event kinds, used as the audit action.
/// </summary>
public static class AgentLifecycleKinds
{
    /// <summary>An identity was registered for an environment.</summary>
    public const string IdentityCreated = "identity.created";

    /// <summary>An identity was removed by an identity administrator.</summary>
    public const string IdentityRemoved = "identity.removed";

    /// <summary>An identity's state changed.</summary>
    public const string IdentityStateChanged = "identity.state_changed";

    /// <summary>The sponsor changed.</summary>
    public const string SponsorChanged = "sponsor.changed";

    /// <summary>The sponsor left the organisation; the reassignment timer started.</summary>
    public const string SponsorDeparted = "sponsor.departed";

    /// <summary>A contract version became enforceable or was revoked.</summary>
    public const string ScopeChanged = "scope.changed";

    /// <summary>The agent's lifecycle state changed (approved, promoted to active, suspended, retiring, retired).</summary>
    public const string StateChanged = "state.changed";

    /// <summary>The agent was recertified.</summary>
    public const string Recertified = "recertified";

    /// <summary>A gateway credential (virtual key) was issued.</summary>
    public const string CredentialIssued = "credential.issued";

    /// <summary>A credential was revoked through the provisioner.</summary>
    public const string CredentialRevoked = "credential.revoked";

    /// <summary>A credential revocation waits for its owner's confirmation, or failed.</summary>
    public const string CredentialRevocationPending = "credential.revocation_pending";

    /// <summary>A gateway credential could not be issued (AU-01: issuance failures are identity events too).</summary>
    public const string CredentialIssueFailed = "credential.issue_failed";

    /// <summary>The agent was promoted across class (class-limits): recorded on the enterprise agent and its application successor.</summary>
    public const string Promoted = "promoted";
}
