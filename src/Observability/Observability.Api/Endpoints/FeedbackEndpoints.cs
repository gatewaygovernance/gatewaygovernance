using System.Security.Claims;
using System.Text.Json;
using Evaluation.Harness.Datasets;
using Observability.Api.Security;
using Observability.Core.Directory;
using Observability.Core.Export;
using Observability.Core.Model;
using Observability.Core.Security;
using Observability.Core.Storage;
using Platform.Audit;
using Platform.Observability.Logging;

namespace Observability.Api.Endpoints;

/// <summary>
/// Traces to export as dataset candidates: listed ids, or the agent's flagged traces.
/// </summary>
/// <param name="AgentId">Agent.</param>
/// <param name="TraceIds">Trace ids; when empty, the traces flagged in the last <paramref name="Days"/>.</param>
/// <param name="Days">How far back to look for flagged traces.</param>
public sealed record ExportRequest(Guid AgentId, IReadOnlyList<string>? TraceIds = null, int Days = 30);

/// <summary>
/// Feedback on traces (OB-F13, CP-F06) and export of traces as evaluation dataset items (OB-I06, OB-F15).
/// </summary>
public static class FeedbackEndpoints
{
    /// <summary>Most traces in one export.</summary>
    public const int MaxExport = 100;

    /// <summary>Longest comment kept.</summary>
    public const int MaxComment = 2000;

    /// <summary>
    /// Maps the endpoints.
    /// </summary>
    /// <param name="app">Application.</param>
    public static void MapFeedbackEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/traces/{traceId}/feedback", AddAsync).RequireAuthorization(ObservabilityPolicies.Feedback).WithTags("Feedback");
        app.MapPost("/v1/exports", ExportAsync).RequireAuthorization(ObservabilityPolicies.Export).WithTags("Export");
    }

    /// <summary>
    /// Attaches feedback. A reader or operator gives it only on traces they may see; the feedback role is an application
    /// relaying its users' ratings.
    /// </summary>
    private static async Task<IResult> AddAsync(
        string traceId, FeedbackRequest request, ClaimsPrincipal user, IObservabilityStore store, ViewerScope scope, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (!TraceFeedback.Kinds.Contains(request.Kind)) return TypedResults.BadRequest("kind must be rating, flag or comment.");
        if (request.Kind == "rating" && request.Rating is not (>= 1 and <= 5)) return TypedResults.BadRequest("A rating is 1 to 5.");
        if (request.Comment is { Length: > MaxComment }) return TypedResults.BadRequest($"A comment is at most {MaxComment} characters.");
        var trace = await store.TraceAsync(traceId.ToLowerInvariant(), cancellationToken);
        if (trace is null) return TypedResults.NotFound();
        if (!user.IsInRole(ObservabilityRoles.Feedback) && !await scope.CanSeeAsync(user, trace.Trace.AgentId, cancellationToken)) return TypedResults.NotFound();

        var feedback = new TraceFeedback(Guid.NewGuid(), trace.Trace.TraceId, request.SpanId, request.Kind, request.Kind == "rating" ? request.Rating : null,
            LogRedactor.Default.Redact(request.Comment), user.Subject() ?? "unknown", clock.GetUtcNow());
        await store.AddFeedbackAsync(feedback, cancellationToken);
        return TypedResults.Created($"/v1/traces/{trace.Trace.TraceId}", feedback);
    }

    /// <summary>
    /// Exports traces as pending dataset items. Captured content is used only for a caller with the content role, and
    /// that use is audited as a content view.
    /// </summary>
    private static async Task<IResult> ExportAsync(
        ExportRequest request, ClaimsPrincipal user, IObservabilityStore store, IAgentDirectory directory, ViewerScope scope, AccessAudit audit, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (!await scope.CanSeeAsync(user, request.AgentId, cancellationToken) || await directory.FindAsync(request.AgentId, cancellationToken) is not { } agent) return TypedResults.NotFound();
        var ids = request.TraceIds is { Count: > 0 } listed
            ? listed.Select(t => t.ToLowerInvariant()).Distinct().ToList()
            : (await store.FeedbackAsync(request.AgentId, "flag", clock.GetUtcNow().AddDays(-Math.Clamp(request.Days, 1, 366)), cancellationToken)).Select(f => f.TraceId).Distinct().ToList();
        if (ids.Count > MaxExport) return TypedResults.BadRequest($"At most {MaxExport} traces per export.");

        var withContent = user.IsInRole(ObservabilityRoles.ContentReader);
        if (!audit.IsAccepting) return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var traces = new List<(TraceDetail, IReadOnlyList<SpanContentView>)>();
        foreach (var id in ids)
        {
            if (await store.TraceAsync(id, cancellationToken) is not { } trace || trace.Trace.AgentId != request.AgentId) continue;
            IReadOnlyList<SpanContentView> content = [];
            if (withContent && audit.Record(user, AccessAudit.ContentView, AuditDecisions.Allow, id, request.AgentId)) content = await store.ContentAsync(id, cancellationToken);
            traces.Add((trace, content));
        }

        audit.Record(user, AccessAudit.Export, AuditDecisions.Allow, agentId: request.AgentId);
        var dataset = TraceExport.ToDataset(agent.Key, traces, user.Subject() ?? "unknown", clock.GetUtcNow());
        return TypedResults.Text(JsonSerializer.Serialize(dataset, HarnessJson.Options), "application/json");
    }
}
