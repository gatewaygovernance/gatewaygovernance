using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Platform.Configuration.Hosting;
using Platform.Controls;
using Platform.Policy.Client.Caching;
using Platform.State.Enforcement;

namespace Gateway.Admin;

/// <summary>
/// Request to set an agent's enforcement level.
/// </summary>
/// <param name="Level">Level (normal, throttled, suspended, denied).</param>
/// <param name="Reason">Justification (required).</param>
/// <param name="ExpiresAt">Automatic expiry, if any.</param>
public sealed record EnforcementRequest(EnforcementLevel Level, string Reason, DateTimeOffset? ExpiresAt);

/// <summary>
/// Request to switch the global deny-all on or off.
/// </summary>
/// <param name="DenyAll">Whether all agents are denied.</param>
/// <param name="Reason">Justification (required).</param>
public sealed record DenyAllRequest(bool DenyAll, string Reason);

/// <summary>
/// Admin plane endpoints (<c>/admin/v1</c>): EP-01 enforcement, deny-all, cache flush, and the effective-controls
/// report (ADR-0011). Every action records who
/// made it; changes are published for registry mirroring and SIEM.
/// </summary>
public static class AdminEndpoints
{
    /// <summary>Authorization policy for admin endpoints.</summary>
    public const string Policy = "gateway-admin";

    /// <summary>Read-only admin policy: MFA administrators, or the reconciliation job's app identity (RG-I03).</summary>
    public const string ReadPolicy = "gateway-admin-read";

    /// <summary>
    /// Maps the admin endpoints, answering only to requests received on the admin port (never matched by the Host
    /// header, so on the data-plane port they are 404).
    /// </summary>
    /// <param name="app">Route builder.</param>
    /// <param name="port">Admin port.</param>
    /// <returns>The route builder for chaining.</returns>
    public static IEndpointRouteBuilder MapGatewayAdmin(this IEndpointRouteBuilder app, int port)
    {
        // Every admin endpoint needs at least read access; changes additionally need an MFA administrator (admin-mfa).
        var group = app.MapGroup("/admin/v1").RequireAdminPort(port).RequireAuthorization(ReadPolicy).WithTags("Admin");
        var changes = group.MapGroup(string.Empty).RequireAuthorization(Policy);

        group.MapGet("/enforcement", async (IEnforcementStore store, CancellationToken ct) => TypedResults.Ok(await store.ListAsync(ct)));
        group.MapGet("/controls", (IControls controls) => TypedResults.Ok(controls.Report()));

        changes.MapPut("/enforcement/agents/{agentId:guid}", (Guid agentId, EnforcementRequest request, ClaimsPrincipal user, IEnforcementStore store, TimeProvider clock, CancellationToken ct) =>
            SetAsync(store, new EnforcementAction(agentId, request.Level, request.Reason, ActorOf(user), clock.GetUtcNow(), request.ExpiresAt), ct));

        changes.MapDelete("/enforcement/agents/{agentId:guid}", (Guid agentId, ClaimsPrincipal user, IEnforcementStore store, TimeProvider clock, CancellationToken ct) =>
            SetAsync(store, new EnforcementAction(agentId, EnforcementLevel.Normal, "Restored by administrator", ActorOf(user), clock.GetUtcNow(), null), ct));

        changes.MapPut("/enforcement/global", (DenyAllRequest request, ClaimsPrincipal user, IEnforcementStore store, TimeProvider clock, CancellationToken ct) =>
            SetAsync(store, new EnforcementAction(null, request.DenyAll ? EnforcementLevel.Denied : EnforcementLevel.Normal, request.Reason, ActorOf(user), clock.GetUtcNow(), null), ct));

        changes.MapPost("/policy-cache/flush", async (IPolicyCacheStore cache, CancellationToken ct) =>
        {
            await cache.InvalidateAllAsync(ct);
            return TypedResults.NoContent();
        });

        return app;
    }

    /// <summary>
    /// Validates and applies an enforcement action.
    /// </summary>
    private static async Task<IResult> SetAsync(IEnforcementStore store, EnforcementAction action, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(action.Reason))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "A reason is required.");
        }

        await store.SetAsync(action, cancellationToken);
        return TypedResults.Ok(action);
    }

    /// <summary>
    /// Returns the administrator's stable identity.
    /// </summary>
    private static string ActorOf(ClaimsPrincipal user) => user.FindFirst("oid")?.Value ?? user.FindFirst("sub")?.Value ?? "unknown";
}
