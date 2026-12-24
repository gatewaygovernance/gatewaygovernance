using Registry.Domain.Agents;
using Registry.Domain.Common;

namespace Registry.Domain.Attestations;

/// <summary>
/// Evidence that an agent's identity principal was verified by an attester (identity-attestation), valid until it expires.
/// </summary>
public sealed class Attestation : IAuditable
{
    /// <summary>Required by EF Core for materialization.</summary>
    private Attestation()
    {
    }

    /// <summary>
    /// Records an attestation.
    /// </summary>
    /// <param name="agentId">Attested agent.</param>
    /// <param name="method">Attestation method, e.g. <c>workload-identity-federation</c>.</param>
    /// <param name="subject">Identity principal that was attested; must match one of the agent's environments.</param>
    /// <param name="attesterId">Identity of the attester.</param>
    /// <param name="evidenceReference">Pointer to the evidence.</param>
    /// <param name="expiresAt">Expiry time; must be in the future.</param>
    /// <param name="now">Current time.</param>
    /// <exception cref="DomainRuleException">When the expiry is not in the future.</exception>
    public Attestation(
        Guid agentId,
        string method,
        string subject,
        string attesterId,
        string evidenceReference,
        DateTimeOffset expiresAt,
        DateTimeOffset now)
    {
        if (expiresAt <= now)
        {
            throw new DomainRuleException("attestation.expiry_in_past", "An attestation must expire in the future.");
        }

        Id = Guid.NewGuid();
        AgentId = Guard.NotEmpty(agentId, "agentId");
        Method = Guard.NotBlank(method, "method");
        Subject = Guard.NotBlank(subject, "subject");
        AttesterId = Guard.NotBlank(attesterId, "attesterId");
        EvidenceReference = Guard.NotBlank(evidenceReference, "evidenceReference");
        AttestedAt = now;
        ExpiresAt = expiresAt;
    }

    /// <summary>
    /// Records an attestation of one of the agent's environment identity principals.
    /// </summary>
    /// <param name="agent">Attested agent.</param>
    /// <param name="method">Attestation method.</param>
    /// <param name="subject">Attested identity principal; must be one of the agent's environment principals.</param>
    /// <param name="attesterId">Identity of the attester.</param>
    /// <param name="evidenceReference">Pointer to the evidence.</param>
    /// <param name="expiresAt">Expiry time.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The new attestation.</returns>
    /// <exception cref="DomainRuleException">When the subject is not one of the agent's principals or the agent is retired.</exception>
    public static Attestation ForAgent(
        Agent agent,
        string method,
        string subject,
        string attesterId,
        string evidenceReference,
        DateTimeOffset expiresAt,
        DateTimeOffset now)
    {
        if (agent.LifecycleState == LifecycleState.Retired)
        {
            throw new DomainRuleException("lifecycle.retired", "A retired agent cannot be attested.");
        }

        var principal = Guard.NotBlank(subject, "subject");
        if (!agent.Environments.Any(e => e.IdentityPrincipalId == principal))
        {
            throw new DomainRuleException(
                "attestation.subject_unknown",
                $"'{principal}' is not an identity principal of any of the agent's environments.");
        }

        return new Attestation(agent.Id, method, principal, attesterId, evidenceReference, expiresAt, now);
    }

    /// <summary>Primary key.</summary>
    public Guid Id { get; private set; }

    /// <summary>Attested agent.</summary>
    public Guid AgentId { get; private set; }

    /// <summary>Attestation method.</summary>
    public string Method { get; private set; } = string.Empty;

    /// <summary>Attested identity principal.</summary>
    public string Subject { get; private set; } = string.Empty;

    /// <summary>Identity of the attester.</summary>
    public string AttesterId { get; private set; } = string.Empty;

    /// <summary>Pointer to the evidence.</summary>
    public string EvidenceReference { get; private set; } = string.Empty;

    /// <summary>Attestation time.</summary>
    public DateTimeOffset AttestedAt { get; private set; }

    /// <summary>Expiry time.</summary>
    public DateTimeOffset ExpiresAt { get; private set; }

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Returns whether the attestation is still valid at the given time.
    /// </summary>
    /// <param name="now">Time to evaluate.</param>
    /// <returns><c>true</c> before expiry.</returns>
    public bool IsValidAt(DateTimeOffset now) => now < ExpiresAt;

    /// <inheritdoc />
    public object ToAuditSnapshot() => new { Id, AgentId, Method, Subject, AttesterId, EvidenceReference, AttestedAt, ExpiresAt };
}
