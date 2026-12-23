using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Platform.Policy;
using Registry.Api.Errors;
using Registry.Api.Security;
using Registry.Contracts.Agents;
using Registry.Domain.Common;
using Registry.Domain.Lifecycle;
using Registry.Infrastructure.Persistence;
using DomainAgents = Registry.Domain.Agents;

namespace Registry.Api.Endpoints;

/// <summary>
/// Gateway credentials (virtual keys, ADR-0016 decision 7): identity administrators issue and revoke keys bound to
/// one agent identity; gateways introspect presented keys. The key is returned once, at issue.
/// </summary>
public static class GatewayCredentialEndpoints
{
    /// <summary>
    /// Maps the administration endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapGatewayCredentialEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/agents/{id:guid}/identities/{environment}/credentials").WithTags("Agents");
        group.MapGet("/", ListAsync);
        group.MapPost("/", IssueAsync).RequireAuthorization(RegistryPolicies.IdentityAdmin);
        group.MapPost("/{credentialId:guid}/revocation", RevokeAsync).RequireAuthorization(RegistryPolicies.IdentityAdmin);
    }

    /// <summary>
    /// Maps introspection on the gateway group.
    /// </summary>
    /// <param name="gateway">The <c>/v1/gateway</c> group.</param>
    public static void MapCredentialIntrospection(this RouteGroupBuilder gateway) =>
        gateway.MapPost("/credentials/introspection", IntrospectAsync);

    /// <summary>
    /// Issues a key and returns it once.
    /// </summary>
    private static async Task<IResult> IssueAsync(
        Guid id, string environment, CredentialIssueRequest request, ClaimsPrincipal user, RegistryDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (await db.Agents.FindAsync([id], cancellationToken) is not { } agent) return ApiProblems.NotFound("agent", id);
        var env = EnumText.Parse<DomainAgents.EnvironmentType>(environment, "environment");
        IssuedCredentialResponse issued;
        try
        {
            issued = Issue(db, agent, env, request.LifetimeDays, user.RequiredActorId(), clock.GetUtcNow());
        }
        catch (DomainRuleException refused)
        {
            agent.NoteCredentialIssueFailed(env, string.Join(", ", refused.Violations.Select(v => v.Code)), clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            throw;
        }

        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/v1/agents/{id}/identities/{environment}/credentials/{issued.Credential.Id}", issued);
    }

    /// <summary>
    /// Issues a key for an agent identity and records it; the caller saves.
    /// </summary>
    /// <param name="db">Registry database context.</param>
    /// <param name="agent">Agent.</param>
    /// <param name="environment">Identity environment.</param>
    /// <param name="lifetimeDays">Lifetime in days, or <c>null</c> for the default.</param>
    /// <param name="actor">Issuing actor.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The key's record and the key.</returns>
    internal static IssuedCredentialResponse Issue(RegistryDbContext db, DomainAgents.Agent agent, DomainAgents.EnvironmentType environment, int? lifetimeDays, string actor, DateTimeOffset now)
    {
        var (credential, secret) = GatewayCredential.Issue(agent, environment, lifetimeDays, actor, now);
        db.GatewayCredentials.Add(credential);
        agent.NoteCredentialIssued(credential.EnvironmentType, credential.Last4, credential.ExpiresAt, now);
        return new IssuedCredentialResponse(ToDto(credential, now), secret);
    }

    /// <summary>
    /// Lists an identity's keys, without secrets.
    /// </summary>
    private static async Task<IResult> ListAsync(Guid id, string environment, RegistryDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        var env = EnumText.Parse<DomainAgents.EnvironmentType>(environment, "environment");
        var now = clock.GetUtcNow();
        return TypedResults.Ok((await db.GatewayCredentials.AsNoTracking().Where(c => c.AgentId == id && c.EnvironmentType == env).OrderByDescending(c => c.IssuedAt).ToListAsync(cancellationToken))
            .Select(c => ToDto(c, now))
            .ToList());
    }

    /// <summary>
    /// Revokes a key.
    /// </summary>
    private static async Task<IResult> RevokeAsync(
        Guid id, string environment, Guid credentialId, CredentialRevocationRequest request, ClaimsPrincipal user, RegistryDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (await db.GatewayCredentials.FirstOrDefaultAsync(c => c.Id == credentialId && c.AgentId == id, cancellationToken) is not { } credential)
        {
            return ApiProblems.NotFound("credential", credentialId);
        }

        var now = clock.GetUtcNow();
        if (credential.Revoke(user.RequiredActorId(), request.Reason, now) && await db.Agents.FindAsync([id], cancellationToken) is { } agent)
        {
            agent.NoteCredentialRevocation(credential.EnvironmentType, true, $"gateway key …{credential.Last4} revoked: {request.Reason}", now);
        }

        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(ToDto(credential, now));
    }

    /// <summary>
    /// Introspects a presented key. Unknown, revoked and expired keys, and keys whose agent or identity is not active,
    /// are all just inactive, so a caller learns nothing about why.
    /// </summary>
    private static async Task<IResult> IntrospectAsync(CredentialIntrospectionRequest request, RegistryDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Key) || !request.Key.StartsWith(GatewayCredential.Prefix, StringComparison.Ordinal)) return TypedResults.Ok(CredentialIntrospection.Inactive);
        var hash = GatewayCredential.Hash(request.Key);
        var credential = await db.GatewayCredentials.AsNoTracking().FirstOrDefaultAsync(c => c.SecretHash == hash, cancellationToken);
        var now = clock.GetUtcNow();
        if (credential is null || !credential.IsUsableAt(now)) return TypedResults.Ok(CredentialIntrospection.Inactive);

        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == credential.AgentId, cancellationToken);
        var identity = agent?.Environments.FirstOrDefault(e => e.IdentityPrincipalId == credential.PrincipalId);
        if (agent?.LifecycleState != DomainAgents.LifecycleState.Active || identity?.State != DomainAgents.IdentityState.Active) return TypedResults.Ok(CredentialIntrospection.Inactive);

        return TypedResults.Ok(new CredentialIntrospection(true, agent.Id, agent.ExternalKey, credential.PrincipalId, credential.EnvironmentType.ToString().ToLowerInvariant(), credential.ExpiresAt));
    }

    /// <summary>
    /// Maps a key record to its DTO.
    /// </summary>
    private static GatewayCredentialDto ToDto(GatewayCredential c, DateTimeOffset now) =>
        new(c.Id, c.AgentId, c.PrincipalId, c.Last4, c.IssuedBy, c.IssuedAt, c.ExpiresAt, c.RevokedAt, c.RevocationReason, c.IsUsableAt(now));
}
