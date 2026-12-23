using Microsoft.EntityFrameworkCore;
using Registry.Domain.Agents;
using Registry.Domain.BreakGlass;
using Registry.Domain.Contracts;
using Registry.Domain.Lifecycle;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application.Lifecycle;

/// <summary>
/// The retirement process (LC-02, ADR-0012 decision 8). Each step commits on its own and is idempotent, so a failure
/// resumes from where it stopped, on the next call or the next lifecycle sweep:
/// <list type="number">
/// <item>Deny: the agent becomes retiring, so the effective policy is empty and gateways drop their cached copy.</item>
/// <item>Revoke every open contract version and break-glass grant.</item>
/// <item>Disable each identity, revoke its gateway keys, and revoke its credentials through the provisioner.</item>
/// <item>Retire the agent once every revocation is done; until then it stays retiring and the pending revocations are reported.</item>
/// </list>
/// Every step raises lifecycle events, so each is timed and audited.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="revoker">Credential revoker.</param>
/// <param name="clock">Time source.</param>
public sealed class RetirementProcess(RegistryDbContext db, CredentialRevoker revoker, TimeProvider clock)
{
    /// <summary>Actor recorded on contracts and grants the process revokes.</summary>
    private const string ProcessActor = "registry:retirement";

    /// <summary>
    /// Starts retirement and runs it as far as it can go.
    /// </summary>
    /// <param name="agent">Tracked agent.</param>
    /// <param name="reason">Why.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> when the agent is retired; <c>false</c> when revocations are pending.</returns>
    public async Task<bool> StartAsync(Agent agent, string reason, CancellationToken cancellationToken)
    {
        if (agent.BeginRetirement(reason, clock.GetUtcNow())) await db.SaveChangesAsync(cancellationToken);
        return await AdvanceAsync(agent, cancellationToken);
    }

    /// <summary>
    /// Runs the remaining steps for a retiring agent.
    /// </summary>
    /// <param name="agent">Tracked agent.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> when the agent is retired.</returns>
    public async Task<bool> AdvanceAsync(Agent agent, CancellationToken cancellationToken)
    {
        if (agent.LifecycleState == LifecycleState.Retired) return true;
        if (agent.LifecycleState != LifecycleState.Retiring) return false;

        await RevokeAccessAsync(agent, cancellationToken);
        await RevokeIdentitiesAsync(agent, cancellationToken);

        var pending = await db.CredentialRevocations.AnyAsync(r => r.AgentId == agent.Id && r.Status == CredentialRevocationStatus.Pending, cancellationToken);
        if (pending) return false;
        agent.CompleteRetirement(clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Step 2: revokes open contract versions and break-glass grants.
    /// </summary>
    private async Task RevokeAccessAsync(Agent agent, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var contracts = await db.AccessContracts
            .Where(c => c.AgentId == agent.Id && c.Status != ContractStatus.Rejected && c.Status != ContractStatus.Revoked)
            .ToListAsync(cancellationToken);
        var grants = await db.BreakGlassGrants
            .Where(g => g.AgentId == agent.Id && (g.Status == BreakGlassStatus.Requested || g.Status == BreakGlassStatus.Active))
            .ToListAsync(cancellationToken);
        if (contracts.Count == 0 && grants.Count == 0) return;

        foreach (var contract in contracts) contract.Revoke(ProcessActor, "agent retirement", now);
        foreach (var grant in grants) grant.Revoke(ProcessActor, "agent retirement", now);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Step 3: disables each identity and makes sure each has a retirement revocation, including identities an
    /// administrator disabled before retirement started.
    /// </summary>
    private async Task RevokeIdentitiesAsync(Agent agent, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var revoked = await db.CredentialRevocations.AsNoTracking()
            .Where(r => r.AgentId == agent.Id && r.Reason == CredentialRevoker.Retirement)
            .Select(r => r.PrincipalId)
            .ToListAsync(cancellationToken);
        agent.DisableIdentitiesForRetirement(now);
        foreach (var key in await db.GatewayCredentials.Where(c => c.AgentId == agent.Id && c.RevokedAt == null).ToListAsync(cancellationToken))
        {
            if (key.Revoke(ProcessActor, "agent retirement", now)) agent.NoteCredentialRevocation(key.EnvironmentType, true, $"gateway key …{key.Last4} revoked", now);
        }

        var missing = agent.Environments.Where(e => !revoked.Contains(e.IdentityPrincipalId)).ToList();
        foreach (var identity in missing) await revoker.RevokeAsync(agent, identity, CredentialRevoker.Retirement, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }
}
