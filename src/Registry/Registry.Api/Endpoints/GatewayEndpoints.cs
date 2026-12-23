using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Platform.Security.Hashing;
using Registry.Api.Application.Gateway;
using Registry.Api.Errors;
using Registry.Api.Mapping;
using Registry.Api.Security;
using Registry.Domain.Catalog;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Persistence;
using Registry.Infrastructure.Serialization;

namespace Registry.Api.Endpoints;

/// <summary>
/// Read API for enforcement points (<c>/v1/gateway</c>, MG-I01, RG-I02): effective policy by identity principal and the
/// routable catalog. Responses carry an ETag so gateways can revalidate cheaply (<c>If-None-Match</c> returns 304).
/// Only gateway service principals may call these endpoints.
/// </summary>
public static class GatewayEndpoints
{
    /// <summary>
    /// Maps the gateway endpoints on their own group (not under the human-facing read policy).
    /// </summary>
    /// <param name="app">Route builder.</param>
    public static void MapGatewayEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/v1/gateway").WithTags("Gateway").RequireAuthorization(RegistryPolicies.Gateway);
        group.MapGet("/policies/{principalId}", GetPolicyAsync);
        group.MapGet("/catalog", GetCatalogAsync);
        group.MapGatewayExceptionConfirmation();
        group.MapDelegationCheck();
        group.MapModelAllowlist();
        group.MapCredentialIntrospection();
    }

    /// <summary>
    /// Returns the effective policy for an identity principal, or 404 when no registered agent owns it (gateways deny).
    /// </summary>
    private static async Task<IResult> GetPolicyAsync(
        string principalId,
        HttpContext http,
        EffectivePolicyBuilder builder,
        CancellationToken cancellationToken) =>
        await builder.BuildForPrincipalAsync(principalId, cancellationToken) is { } policy
            ? WithETag(http, policy)
            : ApiProblems.NotFound("identity principal", principalId);

    /// <summary>
    /// Returns every active server with its tools and pinned manifest hashes.
    /// </summary>
    private static async Task<IResult> GetCatalogAsync(HttpContext http, RegistryDbContext db, ComplianceContext compliance, CancellationToken cancellationToken)
    {
        var servers = await db.McpServers.AsNoTracking()
            .Where(s => s.Status == ServerStatus.Active)
            .OrderBy(s => s.Key)
            .ToListAsync(cancellationToken);
        return WithETag(http, servers.Select(s => s.ToGatewayDto(compliance)).ToList());
    }

    /// <summary>
    /// Sets a strong ETag from the body hash and returns 304 when the client already has it.
    /// </summary>
    private static IResult WithETag(HttpContext http, object body)
    {
        var etag = $"\"{Sha256Hex.Of(RegistryJson.Serialize(body))}\"";
        http.Response.Headers[HeaderNames.ETag] = etag;
        http.Response.Headers[HeaderNames.CacheControl] = "no-cache";
        return http.Request.Headers[HeaderNames.IfNoneMatch].ToString() == etag
            ? TypedResults.StatusCode(StatusCodes.Status304NotModified)
            : TypedResults.Ok(body);
    }
}
