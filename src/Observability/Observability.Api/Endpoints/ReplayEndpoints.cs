using System.Security.Claims;
using Microsoft.Extensions.Options;
using Observability.Api.Replay;
using Observability.Api.Security;
using Observability.Core.Ingestion;
using Observability.Core.Replay;
using Observability.Core.Security;
using Observability.Core.Storage;
using Platform.Audit;

namespace Observability.Api.Endpoints;

/// <summary>
/// Replay of a trace against another prompt version or model through the harness, and the comparison view (OB-F15).
/// Replaying sends the trace's captured message to an agent, so it needs the replay and content roles within the
/// caller's scope, it is rate limited per caller, and it is audited before it runs.
/// </summary>
public static class ReplayEndpoints
{
    /// <summary>Rate-limit policy name.</summary>
    public const string RateLimitPolicy = "replay";

    /// <summary>
    /// Maps the endpoints.
    /// </summary>
    /// <param name="app">Application.</param>
    public static void MapReplayEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/agents/{agentId:guid}/replay-targets", TargetsAsync).RequireAuthorization(ObservabilityPolicies.Replay).WithTags("Replay");
        app.MapPost("/v1/traces/{traceId}/replays", ReplayAsync).RequireAuthorization(ObservabilityPolicies.Replay).RequireRateLimiting(RateLimitPolicy).WithTags("Replay");
        app.MapGet("/v1/traces/{traceId}/replays", ListAsync).RequireAuthorization(ObservabilityPolicies.Read).WithTags("Replay");
        app.MapGet("/v1/replays/{replayId:guid}", ComparisonAsync).RequireAuthorization(ObservabilityPolicies.Read).WithTags("Replay");
    }

    /// <summary>
    /// The targets configured for an agent.
    /// </summary>
    private static async Task<IResult> TargetsAsync(Guid agentId, ClaimsPrincipal user, ViewerScope scope, IOptions<ReplayOptions> options, CancellationToken cancellationToken) =>
        await scope.CanSeeAsync(user, agentId, cancellationToken)
            ? TypedResults.Ok(options.Value.Targets.Where(t => t.Value.AgentId == agentId).Select(t => new ReplayTargetView(t.Key, t.Value.Label)).OrderBy(t => t.Name, StringComparer.Ordinal).ToList())
            : TypedResults.NotFound();

    /// <summary>
    /// Replays a trace on a target and records the result, linked to the trace.
    /// </summary>
    private static async Task<IResult> ReplayAsync(
        string traceId, ReplayRequest request, ClaimsPrincipal user, IObservabilityStore store, ViewerScope scope, AccessAudit audit, TraceReplayer replayer,
        IOptions<ReplayOptions> replayOptions, IOptions<ObservabilityOptions> options, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (request.Target is null || !replayOptions.Value.Targets.TryGetValue(request.Target, out var target)) return TypedResults.BadRequest("target is not a configured replay target.");
        var trace = await store.TraceAsync(traceId.ToLowerInvariant(), cancellationToken);
        if (trace is null || !await scope.CanSeeAsync(user, trace.Trace.AgentId, cancellationToken)) return TypedResults.NotFound();
        if (trace.Trace.AgentId != target.AgentId) return TypedResults.BadRequest("target is not a deployment of this trace's agent.");

        var content = await store.ContentAsync(trace.Trace.TraceId, cancellationToken);
        if (!content.Any(c => !string.IsNullOrWhiteSpace(c.Input)))
        {
            audit.Record(user, AccessAudit.Replay, AuditDecisions.Deny, trace.Trace.TraceId, trace.Trace.AgentId, "no_captured_content");
            return TypedResults.Conflict("The trace has no captured content to replay; content is captured only for agents whose contract allows it.");
        }

        if (!audit.IsAccepting
            || !audit.Record(user, AccessAudit.ContentView, AuditDecisions.Allow, trace.Trace.TraceId, trace.Trace.AgentId)
            || !audit.Record(user, AccessAudit.Replay, AuditDecisions.Allow, trace.Trace.TraceId, trace.Trace.AgentId))
            return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var (replay, answer) = await replayer.ReplayAsync(trace, content, request.Target, target, user.Subject() ?? "unknown", cancellationToken);
        await store.AddReplayAsync(replay, answer, clock.GetUtcNow().AddDays(options.Value.ContentRetentionDays), cancellationToken);
        return TypedResults.Created($"/v1/replays/{replay.Id}", replay);
    }

    /// <summary>
    /// A trace's replays.
    /// </summary>
    private static async Task<IResult> ListAsync(string traceId, ClaimsPrincipal user, IObservabilityStore store, ViewerScope scope, AccessAudit audit, CancellationToken cancellationToken)
    {
        var trace = await store.TraceAsync(traceId.ToLowerInvariant(), cancellationToken);
        if (trace is null || !await scope.CanSeeAsync(user, trace.Trace.AgentId, cancellationToken)) return TypedResults.NotFound();
        audit.Record(user, AccessAudit.TraceRead, AuditDecisions.Allow, trace.Trace.TraceId, trace.Trace.AgentId);
        return TypedResults.Ok(await store.ReplaysAsync(trace.Trace.TraceId, cancellationToken));
    }

    /// <summary>
    /// The comparison view: both sides, and their text for the content role while the audit sink accepts the record
    /// of it.
    /// </summary>
    private static async Task<IResult> ComparisonAsync(Guid replayId, ClaimsPrincipal user, IObservabilityStore store, ViewerScope scope, AccessAudit audit, CancellationToken cancellationToken)
    {
        var replay = await store.ReplayAsync(replayId, cancellationToken);
        if (replay is null || !await scope.CanSeeAsync(user, replay.AgentId, cancellationToken)) return TypedResults.NotFound();
        audit.Record(user, AccessAudit.TraceRead, AuditDecisions.Allow, replay.TraceId, replay.AgentId);

        ReplayContent? text = null;
        if (user.IsInRole(ObservabilityRoles.ContentReader) && audit.IsAccepting && audit.Record(user, AccessAudit.ContentView, AuditDecisions.Allow, replay.TraceId, replay.AgentId))
        {
            var content = await store.ContentAsync(replay.TraceId, cancellationToken);
            text = new ReplayContent(
                content.Select(c => c.Input).FirstOrDefault(i => !string.IsNullOrWhiteSpace(i)),
                content.Select(c => c.Output).LastOrDefault(o => !string.IsNullOrWhiteSpace(o)),
                await store.ReplayAnswerAsync(replay.Id, cancellationToken));
        }

        return TypedResults.Ok(new ReplayComparison(replay, text));
    }
}
