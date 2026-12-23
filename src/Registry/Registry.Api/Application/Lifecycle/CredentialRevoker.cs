using Registry.Domain.Agents;
using Registry.Domain.Lifecycle;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application.Lifecycle;

/// <summary>
/// Asks the provisioner to revoke an identity's credentials and records the outcome (ADR-0012 decision 8). An adapter
/// failure is recorded as pending, never lost: the identity is already refused by the registry, and the credential
/// waits for its owner like one the adapter cannot revoke.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="provisioner">Identity provisioner.</param>
/// <param name="logger">Logger.</param>
public sealed class CredentialRevoker(RegistryDbContext db, IIdentityProvisioner provisioner, ILogger<CredentialRevoker> logger)
{
    /// <summary>Reason recorded for retirement.</summary>
    public const string Retirement = "retirement";

    /// <summary>Reason recorded for an unreassigned sponsor.</summary>
    public const string SponsorDeparture = "sponsor-departure";

    /// <summary>
    /// Revokes one identity's credentials and adds the record to the context (the caller saves).
    /// </summary>
    /// <param name="agent">Agent.</param>
    /// <param name="identity">Identity.</param>
    /// <param name="reason"><see cref="Retirement"/> or <see cref="SponsorDeparture"/>.</param>
    /// <param name="now">Current time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The record.</returns>
    public async Task<CredentialRevocation> RevokeAsync(Agent agent, AgentIdentity identity, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var request = new IdentityRevocationRequest(
            agent.Id, agent.ExternalKey, identity.EnvironmentType.ToString().ToLowerInvariant(), identity.IdentityPrincipalId,
            identity.IdentityProvider, identity.CredentialKind.ToString().ToLowerInvariant(), reason);
        IdentityRevocationResult result;
        try
        {
            result = await provisioner.RevokeAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Provisioner {Adapter} failed to revoke {Principal}; the revocation is left for its owner.", provisioner.Name, identity.IdentityPrincipalId);
            result = new IdentityRevocationResult(false, $"The {provisioner.Name} adapter failed: {ex.Message}");
        }

        var revocation = CredentialRevocation.Record(agent.Id, identity, reason, provisioner.Name, result.Revoked, result.Detail, now);
        db.CredentialRevocations.Add(revocation);
        agent.NoteCredentialRevocation(identity.EnvironmentType, result.Revoked, result.Detail ?? reason, now);
        return revocation;
    }
}
