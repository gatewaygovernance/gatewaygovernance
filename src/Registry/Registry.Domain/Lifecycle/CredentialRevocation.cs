using Registry.Domain.Agents;
using Registry.Domain.Common;

namespace Registry.Domain.Lifecycle;

/// <summary>
/// Where a credential revocation stands.
/// </summary>
public enum CredentialRevocationStatus
{
    /// <summary>The provisioner revoked it.</summary>
    Revoked,

    /// <summary>The provisioner could not revoke it (the <c>external</c> adapter, or a failure); its owner must revoke and confirm.</summary>
    Pending,

    /// <summary>An identity administrator confirmed it was revoked outside the registry.</summary>
    Confirmed,
}

/// <summary>
/// Revocation of one identity's credentials, for retirement or an unreassigned sponsor (ADR-0012 decision 8). The
/// registry refuses the identity at once either way; this record tracks the credential itself until it is gone, and is
/// reported while pending.
/// </summary>
public sealed class CredentialRevocation : IAuditable
{
    private CredentialRevocation()
    {
    }

    /// <summary>Record id.</summary>
    public Guid Id { get; private set; }

    /// <summary>Agent.</summary>
    public Guid AgentId { get; private set; }

    /// <summary>Environment.</summary>
    public EnvironmentType EnvironmentType { get; private set; }

    /// <summary>Identity principal.</summary>
    public string PrincipalId { get; private set; } = string.Empty;

    /// <summary>What the identity authenticates with.</summary>
    public CredentialKind CredentialKind { get; private set; }

    /// <summary>Why: <c>retirement</c> or <c>sponsor-departure</c>.</summary>
    public string Reason { get; private set; } = string.Empty;

    /// <summary>Provisioner adapter that handled it.</summary>
    public string Adapter { get; private set; } = string.Empty;

    /// <summary>When it was requested.</summary>
    public DateTimeOffset RequestedAt { get; private set; }

    /// <summary>Status.</summary>
    public CredentialRevocationStatus Status { get; private set; }

    /// <summary>What the adapter reported.</summary>
    public string? Detail { get; private set; }

    /// <summary>Who confirmed a pending revocation.</summary>
    public string? ConfirmedBy { get; private set; }

    /// <summary>When.</summary>
    public DateTimeOffset? ConfirmedAt { get; private set; }

    /// <summary>Whether the credential is known to be gone.</summary>
    public bool IsDone => Status != CredentialRevocationStatus.Pending;

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Records the outcome of asking the provisioner to revoke.
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="identity">Identity.</param>
    /// <param name="reason">Why.</param>
    /// <param name="adapter">Provisioner adapter name.</param>
    /// <param name="revoked">Whether the adapter revoked it.</param>
    /// <param name="detail">What the adapter reported.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The record.</returns>
    public static CredentialRevocation Record(Guid agentId, AgentIdentity identity, string reason, string adapter, bool revoked, string? detail, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        AgentId = agentId,
        EnvironmentType = identity.EnvironmentType,
        PrincipalId = identity.IdentityPrincipalId,
        CredentialKind = identity.CredentialKind,
        Reason = Guard.NotBlank(reason, "reason"),
        Adapter = Guard.NotBlank(adapter, "adapter"),
        RequestedAt = now,
        Status = revoked ? CredentialRevocationStatus.Revoked : CredentialRevocationStatus.Pending,
        Detail = Guard.Optional(detail),
    };

    /// <summary>
    /// Confirms that a pending credential was revoked outside the registry.
    /// </summary>
    /// <param name="actorId">Identity administrator.</param>
    /// <param name="now">Current time.</param>
    /// <exception cref="DomainRuleException">When the revocation is not pending.</exception>
    public void Confirm(string actorId, DateTimeOffset now)
    {
        if (Status != CredentialRevocationStatus.Pending) throw new DomainRuleException("revocation.not_pending", $"The revocation is already {Status.ToString().ToLowerInvariant()}.");
        Status = CredentialRevocationStatus.Confirmed;
        ConfirmedBy = Guard.NotBlank(actorId, "actorId");
        ConfirmedAt = now;
    }

    /// <inheritdoc />
    public object ToAuditSnapshot() => new { Id, AgentId, EnvironmentType, PrincipalId, CredentialKind, Reason, Adapter, RequestedAt, Status, Detail, ConfirmedBy, ConfirmedAt };
}
