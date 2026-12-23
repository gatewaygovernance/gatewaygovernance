using System.Security.Cryptography;
using System.Text;
using Registry.Domain.Agents;
using Registry.Domain.Common;

namespace Registry.Domain.Lifecycle;

/// <summary>
/// A gateway credential ("virtual key", EB-01, LG-I01, ADR-0016 decision 7) bound to exactly one agent identity. The
/// secret is shown once at issue; the registry keeps only its SHA-256 hash, so a database read cannot reveal a usable
/// key. A key works only while it is unrevoked, unexpired, and its agent and identity are active.
/// </summary>
public sealed class GatewayCredential : IAuditable
{
    /// <summary>Prefix of issued keys, so leaked keys are recognizable by secret scanners.</summary>
    public const string Prefix = "mcpk_";

    /// <summary>Longest lifetime a key may be issued for.</summary>
    public const int MaxLifetimeDays = 90;

    /// <summary>Lifetime when none is requested.</summary>
    public const int DefaultLifetimeDays = 30;

    private GatewayCredential()
    {
    }

    /// <summary>Record id.</summary>
    public Guid Id { get; private set; }

    /// <summary>Agent.</summary>
    public Guid AgentId { get; private set; }

    /// <summary>Environment of the bound identity.</summary>
    public EnvironmentType EnvironmentType { get; private set; }

    /// <summary>Bound identity principal.</summary>
    public string PrincipalId { get; private set; } = string.Empty;

    /// <summary>Lower-case hex SHA-256 of the key.</summary>
    public string SecretHash { get; private set; } = string.Empty;

    /// <summary>Last four characters of the key, to tell keys apart.</summary>
    public string Last4 { get; private set; } = string.Empty;

    /// <summary>Who issued it.</summary>
    public string IssuedBy { get; private set; } = string.Empty;

    /// <summary>When it was issued.</summary>
    public DateTimeOffset IssuedAt { get; private set; }

    /// <summary>When it stops working.</summary>
    public DateTimeOffset ExpiresAt { get; private set; }

    /// <summary>When it was revoked, if it was.</summary>
    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>Who revoked it.</summary>
    public string? RevokedBy { get; private set; }

    /// <summary>Why.</summary>
    public string? RevocationReason { get; private set; }

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Issues a key for one of the agent's identities.
    /// </summary>
    /// <param name="agent">Agent.</param>
    /// <param name="environment">Environment of the identity.</param>
    /// <param name="lifetimeDays">Lifetime, 1 to <see cref="MaxLifetimeDays"/>; <see cref="DefaultLifetimeDays"/> when <c>null</c>.</param>
    /// <param name="issuedBy">Issuing administrator.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The record and the key, which is never stored.</returns>
    /// <exception cref="DomainRuleException">When the agent or identity cannot hold keys, or the lifetime is out of range.</exception>
    public static (GatewayCredential Credential, string Secret) Issue(Agent agent, EnvironmentType environment, int? lifetimeDays, string issuedBy, DateTimeOffset now)
    {
        if (agent.LifecycleState is LifecycleState.Retired or LifecycleState.Retiring)
        {
            throw new DomainRuleException("credential.agent_retired", "A retiring or retired agent cannot be issued keys.");
        }

        var identity = agent.IdentityIn(environment)
                       ?? throw new DomainRuleException("agent.identity_not_found", $"The agent has no {environment} identity.");
        if (identity.State != IdentityState.Active) throw new DomainRuleException("credential.identity_not_active", $"The {environment} identity is {identity.State}.");

        var days = Guard.InRange(lifetimeDays ?? DefaultLifetimeDays, 1, MaxLifetimeDays, "lifetimeDays");
        var secret = Prefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var credential = new GatewayCredential
        {
            Id = Guid.NewGuid(),
            AgentId = agent.Id,
            EnvironmentType = environment,
            PrincipalId = identity.IdentityPrincipalId,
            SecretHash = Hash(secret),
            Last4 = secret[^4..],
            IssuedBy = Guard.NotBlank(issuedBy, "issuedBy"),
            IssuedAt = now,
            ExpiresAt = now.AddDays(days),
        };
        return (credential, secret);
    }

    /// <summary>
    /// Returns the stored hash of a presented key.
    /// </summary>
    /// <param name="secret">Presented key.</param>
    /// <returns>Lower-case hex SHA-256.</returns>
    public static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    /// <summary>
    /// Returns whether the key itself is usable (not revoked, not expired); the agent and identity are checked by the caller.
    /// </summary>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when usable.</returns>
    public bool IsUsableAt(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now;

    /// <summary>
    /// Revokes the key; revoking an already revoked key is a no-op.
    /// </summary>
    /// <param name="actorId">Who.</param>
    /// <param name="reason">Why.</param>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when it was revoked now.</returns>
    public bool Revoke(string actorId, string reason, DateTimeOffset now)
    {
        if (RevokedAt is not null) return false;
        RevokedAt = now;
        RevokedBy = Guard.NotBlank(actorId, "actorId");
        RevocationReason = Guard.NotBlank(reason, "reason");
        return true;
    }

    /// <inheritdoc />
    public object ToAuditSnapshot() => new { Id, AgentId, EnvironmentType, PrincipalId, Last4, IssuedBy, IssuedAt, ExpiresAt, RevokedAt, RevokedBy, RevocationReason };
}
