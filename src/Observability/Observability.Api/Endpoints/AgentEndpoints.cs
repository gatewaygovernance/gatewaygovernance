using System.Security.Claims;
using Observability.Api.Security;
using Observability.Api.Views;
using Observability.Core.Directory;
using Observability.Core.Packs;
using Observability.Core.Security;
using Observability.Core.Storage;
using Platform.Audit;

namespace Observability.Api.Endpoints;

/// <summary>
/// Per-agent views (OB-F06 to OB-F10): the dashboard pack and its panels, signals, cost, drift and feedback, and pack
/// threshold changes. Every view is scoped to the caller's agents.
/// </summary>
public static class AgentEndpoints
{
    /// <summary>
    /// Maps the endpoints.
    /// </summary>
    /// <param name="app">Application.</param>
    public static void MapAgentEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/agents", ListAsync).RequireAuthorization(ObservabilityPolicies.Read).WithTags("Agents");
        var group = app.MapGroup("/v1/agents/{agentId:guid}").RequireAuthorization(ObservabilityPolicies.Read).WithTags("Agents");
        group.MapGet("/dashboard", DashboardAsync);
        group.MapGet("/signals", SignalsAsync);
        group.MapGet("/cost", CostAsync);
        group.MapGet("/drift", DriftAsync);
        group.MapGet("/feedback", FeedbackAsync);
        group.MapPut("/pack/drift", UpdateDriftAsync).RequireAuthorization(ObservabilityPolicies.Operate);
    }

    /// <summary>
    /// The agent and its pack, when the caller may see it; the pack is provisioned now when onboarding missed it.
    /// </summary>
    private static async Task<(AgentProfile Agent, DashboardPack Pack)?> ResolveAsync(
        Guid agentId, ClaimsPrincipal user, ViewerScope scope, IAgentDirectory directory, IObservabilityStore store, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (!await scope.CanSeeAsync(user, agentId, cancellationToken) || await directory.FindAsync(agentId, cancellationToken) is not { } agent) return null;
        var pack = await store.PackAsync(agentId, cancellationToken);
        if (pack is null)
        {
            pack = DashboardPack.Standard(agentId, "backfill", clock.GetUtcNow());
            await store.SavePackAsync(pack, onlyIfMissing: true, cancellationToken);
        }

        return (agent, pack);
    }

    /// <summary>
    /// The agents the caller may see, with their registry metadata.
    /// </summary>
    private static async Task<IResult> ListAsync(ClaimsPrincipal user, ViewerScope scope, IAgentDirectory directory, CancellationToken cancellationToken)
    {
        var visible = await scope.AgentsAsync(user, cancellationToken);
        return TypedResults.Ok((await directory.AgentsAsync(cancellationToken)).Where(a => visible is null || visible.Contains(a.Id)).OrderBy(a => a.Name, StringComparer.Ordinal).ToList());
    }

    private static async Task<IResult> DashboardAsync(
        Guid agentId, ClaimsPrincipal user, ViewerScope scope, IAgentDirectory directory, IObservabilityStore store, AgentViews views, TimeProvider clock, CancellationToken cancellationToken) =>
        await ResolveAsync(agentId, user, scope, directory, store, clock, cancellationToken) is { } resolved
            ? TypedResults.Ok(await views.DashboardAsync(resolved.Agent, resolved.Pack, cancellationToken))
            : TypedResults.NotFound();

    private static async Task<IResult> SignalsAsync(Guid agentId, int? hours, ClaimsPrincipal user, ViewerScope scope, AgentViews views, CancellationToken cancellationToken) =>
        await scope.CanSeeAsync(user, agentId, cancellationToken)
            ? TypedResults.Ok(await views.SignalsAsync(agentId, Math.Clamp(hours ?? 24, 1, 24 * 31), cancellationToken))
            : TypedResults.NotFound();

    private static async Task<IResult> CostAsync(
        Guid agentId, ClaimsPrincipal user, ViewerScope scope, IAgentDirectory directory, IObservabilityStore store, AgentViews views, TimeProvider clock, CancellationToken cancellationToken) =>
        await ResolveAsync(agentId, user, scope, directory, store, clock, cancellationToken) is { } resolved
            ? TypedResults.Ok(await views.CostAsync(resolved.Agent, resolved.Pack, cancellationToken))
            : TypedResults.NotFound();

    private static async Task<IResult> DriftAsync(
        Guid agentId, ClaimsPrincipal user, ViewerScope scope, IAgentDirectory directory, IObservabilityStore store, AgentViews views, TimeProvider clock, CancellationToken cancellationToken) =>
        await ResolveAsync(agentId, user, scope, directory, store, clock, cancellationToken) is { } resolved
            ? TypedResults.Ok(await views.DriftAsync(agentId, resolved.Pack, cancellationToken))
            : TypedResults.NotFound();

    private static async Task<IResult> FeedbackAsync(
        Guid agentId, string? kind, int? days, ClaimsPrincipal user, ViewerScope scope, IObservabilityStore store, TimeProvider clock, CancellationToken cancellationToken) =>
        await scope.CanSeeAsync(user, agentId, cancellationToken)
            ? TypedResults.Ok(await store.FeedbackAsync(agentId, kind, clock.GetUtcNow().AddDays(-Math.Clamp(days ?? 30, 1, 366)), cancellationToken))
            : TypedResults.NotFound();

    /// <summary>
    /// Changes an agent's drift thresholds; audited.
    /// </summary>
    private static async Task<IResult> UpdateDriftAsync(
        Guid agentId, DriftThresholds thresholds, ClaimsPrincipal user, ViewerScope scope, IAgentDirectory directory, IObservabilityStore store, AccessAudit audit, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (thresholds.Problems() is { Count: > 0 } problems) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["drift"] = [.. problems] });
        if (await ResolveAsync(agentId, user, scope, directory, store, clock, cancellationToken) is not { } resolved) return TypedResults.NotFound();
        if (!audit.Record(user, AccessAudit.PackChange, AuditDecisions.Allow, agentId: agentId)) return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var pack = resolved.Pack with { Drift = thresholds, UpdatedAt = clock.GetUtcNow(), UpdatedBy = user.Subject() ?? "unknown" };
        await store.SavePackAsync(pack, onlyIfMissing: false, cancellationToken);
        return TypedResults.Ok(pack);
    }
}
