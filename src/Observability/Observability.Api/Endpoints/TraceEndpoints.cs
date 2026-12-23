using System.Security.Claims;
using Observability.Api.Security;
using Observability.Core.Ingestion;
using Observability.Core.Model;
using Observability.Core.Security;
using Observability.Core.Storage;
using Platform.Audit;

namespace Observability.Api.Endpoints;

/// <summary>
/// Trace retrieval and search (OB-F04, OB-F11, CP-F07) and captured content (OB-S02). Every read is scoped to the
/// caller's agents and audited.
/// </summary>
public static class TraceEndpoints
{
    /// <summary>
    /// Maps the endpoints.
    /// </summary>
    /// <param name="app">Application.</param>
    public static void MapTraceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/v1").RequireAuthorization(ObservabilityPolicies.Read).WithTags("Traces");
        group.MapGet("/traces/{traceId}", GetAsync);
        group.MapGet("/traces/{traceId}/content", ContentAsync);
        group.MapGet("/traces", SearchAsync);
        group.MapGet("/sessions/{sessionId}", SessionAsync);
    }

    /// <summary>
    /// One trace, without content.
    /// </summary>
    private static async Task<IResult> GetAsync(string traceId, ClaimsPrincipal user, IObservabilityStore store, ViewerScope scope, AccessAudit audit, CancellationToken cancellationToken)
    {
        var trace = await store.TraceAsync(traceId.ToLowerInvariant(), cancellationToken);
        if (trace is null || !await scope.CanSeeAsync(user, trace.Trace.AgentId, cancellationToken)) return TypedResults.NotFound();
        audit.Record(user, AccessAudit.TraceRead, AuditDecisions.Allow, trace.Trace.TraceId, trace.Trace.AgentId);
        return TypedResults.Ok(trace);
    }

    /// <summary>
    /// A trace's captured content: only for the content role, only while the audit sink accepts the record of it.
    /// </summary>
    private static async Task<IResult> ContentAsync(string traceId, ClaimsPrincipal user, IObservabilityStore store, ViewerScope scope, AccessAudit audit, CancellationToken cancellationToken)
    {
        var trace = await store.TraceAsync(traceId.ToLowerInvariant(), cancellationToken);
        if (trace is null || !await scope.CanSeeAsync(user, trace.Trace.AgentId, cancellationToken)) return TypedResults.NotFound();
        if (!user.IsInRole(ObservabilityRoles.ContentReader))
        {
            audit.Record(user, AccessAudit.ContentView, AuditDecisions.Deny, trace.Trace.TraceId, trace.Trace.AgentId, "content_role_required");
            return TypedResults.Forbid();
        }

        if (!audit.IsAccepting || !audit.Record(user, AccessAudit.ContentView, AuditDecisions.Allow, trace.Trace.TraceId, trace.Trace.AgentId))
            return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
        return TypedResults.Ok(await store.ContentAsync(trace.Trace.TraceId, cancellationToken));
    }

    /// <summary>
    /// Searches traces by any captured dimension.
    /// </summary>
    private static async Task<IResult> SearchAsync(HttpRequest request, ClaimsPrincipal user, IObservabilityStore store, ViewerScope scope, AccessAudit audit, CancellationToken cancellationToken)
    {
        var q = request.Query;
        string? S(string name) => q[name].FirstOrDefault() is { Length: > 0 } v ? v : null;
        if (S("attribute") is { } key && !AttributeNames.IsAllowed(key)) return TypedResults.BadRequest("attribute is not a stored attribute name.");
        if (!TryParse(S("agentId"), out Guid? agentId) || !TryParse(S("from"), out DateTimeOffset? from) || !TryParse(S("to"), out DateTimeOffset? to)
            || !TryParse(S("error"), out bool? error) || !TryParse(S("limit"), out int? limit))
            return TypedResults.BadRequest("agentId, from, to, error and limit must be valid.");

        var filter = new TraceFilter
        {
            Scope = await scope.AgentsAsync(user, cancellationToken),
            AgentId = agentId,
            Persona = S("persona"),
            SessionId = S("session"),
            Subject = S("subject"),
            Environment = S("environment"),
            Model = S("model"),
            PromptVersion = S("promptVersion"),
            Tool = S("tool"),
            Server = S("server"),
            Kind = S("kind"),
            Decision = S("decision"),
            Reason = S("reason"),
            OutcomeClass = S("outcomeClass"),
            Inspection = S("inspection"),
            Error = error,
            AttributeKey = S("attribute"),
            AttributeValue = S("value"),
            From = from,
            To = to,
            Limit = limit ?? 50,
        };
        audit.Record(user, AccessAudit.TraceSearch, AuditDecisions.Allow, agentId: agentId, criteria: Criteria(filter));
        return TypedResults.Ok(await store.SearchAsync(filter, cancellationToken));
    }

    /// <summary>
    /// Every trace of one session (CP-F07).
    /// </summary>
    private static async Task<IResult> SessionAsync(string sessionId, ClaimsPrincipal user, IObservabilityStore store, ViewerScope scope, AccessAudit audit, CancellationToken cancellationToken)
    {
        var filter = new TraceFilter { Scope = await scope.AgentsAsync(user, cancellationToken), SessionId = sessionId, Limit = 500 };
        audit.Record(user, AccessAudit.TraceSearch, AuditDecisions.Allow, criteria: Criteria(filter));
        return TypedResults.Ok(await store.SearchAsync(filter, cancellationToken));
    }

    /// <summary>
    /// The search dimensions given, for the audit event. They are pseudonymous already (subject pseudonym, session
    /// hash, persona), so recording them shows whose activity was viewed without recording any person's identifier.
    /// </summary>
    private static string? Criteria(TraceFilter filter)
    {
        var given = new Dictionary<string, string?>
        {
            ["persona"] = filter.Persona, ["session"] = filter.SessionId, ["subject"] = filter.Subject, ["environment"] = filter.Environment,
            ["model"] = filter.Model, ["promptVersion"] = filter.PromptVersion, ["tool"] = filter.Tool, ["server"] = filter.Server,
            ["kind"] = filter.Kind, ["decision"] = filter.Decision, ["reason"] = filter.Reason, ["outcomeClass"] = filter.OutcomeClass,
            ["inspection"] = filter.Inspection, ["attribute"] = filter.AttributeKey,
        }.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value);
        return given.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(given);
    }

    private static bool TryParse<T>(string? text, out T? value)
        where T : struct, IParsable<T>
    {
        value = null;
        if (text is null) return true;
        if (!T.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var parsed)) return false;
        value = parsed;
        return true;
    }
}
