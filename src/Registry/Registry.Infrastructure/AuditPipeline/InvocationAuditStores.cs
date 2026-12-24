using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Platform.Audit;
using Platform.Audit.Transports;
using Registry.Infrastructure.Persistence;

namespace Registry.Infrastructure.AuditPipeline;

/// <summary>
/// An invocation audit query (call-audit: by agent, tool, subject, time range, decision).
/// </summary>
/// <param name="AgentId">Agent filter.</param>
/// <param name="Tool">Tool filter.</param>
/// <param name="SubjectId">Subject filter.</param>
/// <param name="Decision">Decision filter.</param>
/// <param name="From">Start (inclusive).</param>
/// <param name="To">End (exclusive).</param>
/// <param name="Limit">Page size.</param>
/// <param name="Continuation">Opaque continuation from the previous page.</param>
public sealed record InvocationAuditQuery(
    Guid? AgentId,
    string? Tool,
    string? SubjectId,
    string? Decision,
    DateTimeOffset From,
    DateTimeOffset To,
    int Limit,
    string? Continuation);

/// <summary>
/// A page of events, newest first.
/// </summary>
/// <param name="Events">Events.</param>
/// <param name="Continuation">Token for the next page, or <c>null</c> at the end.</param>
public sealed record InvocationAuditPage(IReadOnlyList<AuditEvent> Events, string? Continuation);

/// <summary>
/// Answers invocation audit queries.
/// </summary>
public interface IInvocationAuditStore
{
    /// <summary>
    /// Runs a query.
    /// </summary>
    /// <param name="query">Query.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A page of events.</returns>
    Task<InvocationAuditPage> QueryAsync(InvocationAuditQuery query, CancellationToken cancellationToken);
}

/// <summary>
/// PostgreSQL store (development): keyset pagination on (timestamp, ingestion id).
/// </summary>
/// <param name="db">Database context.</param>
public sealed class PostgresInvocationAuditStore(RegistryDbContext db) : IInvocationAuditStore
{
    /// <inheritdoc />
    public async Task<InvocationAuditPage> QueryAsync(InvocationAuditQuery query, CancellationToken cancellationToken)
    {
        var rows = db.InvocationAudit.AsNoTracking().Where(r => r.Timestamp >= query.From && r.Timestamp < query.To);
        if (query.AgentId is { } agentId) rows = rows.Where(r => r.AgentId == agentId);
        if (query.Tool is { } tool) rows = rows.Where(r => r.Tool == tool);
        if (query.SubjectId is { } subject) rows = rows.Where(r => r.SubjectId == subject);
        if (query.Decision is { } decision) rows = rows.Where(r => r.Decision == decision);
        if (Cursor.Parse(query.Continuation) is var (time, id))
        {
            rows = rows.Where(r => r.Timestamp < time || (r.Timestamp == time && r.Id < id));
        }

        var page = await rows.OrderByDescending(r => r.Timestamp).ThenByDescending(r => r.Id).Take(query.Limit + 1).ToListAsync(cancellationToken);
        var more = page.Count > query.Limit;
        if (more) page.RemoveAt(page.Count - 1);
        return new InvocationAuditPage(page.Select(r => r.ToEvent()).ToList(), more ? Cursor.Format(page[^1].Timestamp, page[^1].Id) : null);
    }

    /// <summary>
    /// Continuation token encoding: "{utc ticks}:{id}".
    /// </summary>
    private static class Cursor
    {
        /// <summary>Formats a cursor.</summary>
        public static string Format(DateTimeOffset time, long id) => $"{time.UtcTicks}:{id}";

        /// <summary>Parses a cursor, or returns <c>null</c>.</summary>
        public static (DateTimeOffset Time, long Id)? Parse(string? token) =>
            token?.Split(':') is [var ticks, var id] && long.TryParse(ticks, CultureInfo.InvariantCulture, out var t) && long.TryParse(id, CultureInfo.InvariantCulture, out var i)
                ? (new DateTimeOffset(t, TimeSpan.Zero), i)
                : null;
    }
}

/// <summary>
/// Azure Data Explorer store (production): one parameterized KQL query over the hot table and the archive external table
/// (write-once Blob), so history is complete across tiers. Filters are passed as query parameters, never concatenated.
/// </summary>
/// <param name="http">HTTP client.</param>
/// <param name="credential">Credential (managed identity).</param>
/// <param name="options">Pipeline options.</param>
public sealed class AdxInvocationAuditStore(HttpClient http, TokenCredential credential, IOptions<AuditPipelineOptions> options) : IInvocationAuditStore
{
    /// <inheritdoc />
    public async Task<InvocationAuditPage> QueryAsync(InvocationAuditQuery query, CancellationToken cancellationToken)
    {
        var adx = options.Value.Adx;
        var cluster = adx.ClusterUri?.TrimEnd('/') ?? throw new InvalidOperationException("AuditPipeline:Adx:ClusterUri is required.");
        var token = await credential.GetTokenAsync(new TokenRequestContext([$"{cluster}/.default"]), cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{cluster}/v1/rest/query")
        {
            Content = JsonContent.Create(BuildRequest(query, adx)),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var events = ParseRows(await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken)).ToList();

        var more = events.Count > query.Limit;
        if (more) events.RemoveAt(events.Count - 1);
        return new InvocationAuditPage(events, more ? $"{events[^1].Timestamp.UtcTicks}:{events[^1].EventId}" : null);
    }

    /// <summary>
    /// Builds the KQL request body with declared parameters.
    /// </summary>
    /// <param name="query">Query.</param>
    /// <param name="adx">ADX settings.</param>
    /// <returns>Request body.</returns>
    public static JsonObject BuildRequest(InvocationAuditQuery query, AdxOptions adx)
    {
        var (cursorTime, cursorId) = query.Continuation?.Split(':') is [var ticks, var id]
            ? (new DateTimeOffset(long.Parse(ticks, CultureInfo.InvariantCulture), TimeSpan.Zero), id)
            : (query.To, string.Empty);
        var parameters = new Dictionary<string, string>
        {
            ["agentId"] = query.AgentId?.ToString() ?? string.Empty,
            ["tool"] = query.Tool ?? string.Empty,
            ["subjectId"] = query.SubjectId ?? string.Empty,
            ["decision"] = query.Decision ?? string.Empty,
            ["fromTime"] = Kusto(query.From),
            ["toTime"] = Kusto(query.To),
            ["cursorTime"] = Kusto(cursorTime),
            ["cursorId"] = cursorId,
            ["hotFrom"] = Kusto(DateTimeOffset.UtcNow - adx.HotRetention),
            ["lim"] = (query.Limit + 1).ToString(CultureInfo.InvariantCulture),
        };
        var csl = $$"""
            declare query_parameters(agentId:string, tool:string, subjectId:string, decision:string, fromTime:datetime, toTime:datetime, cursorTime:datetime, cursorId:string, hotFrom:datetime, lim:int);
            union ({{adx.HotTable}} | where Timestamp >= hotFrom), (external_table("{{adx.ArchiveTable}}") | where Timestamp < hotFrom)
            | where Timestamp >= fromTime and Timestamp < toTime
            | where isempty(agentId) or tostring(AgentId) == agentId
            | where isempty(tool) or Tool == tool
            | where isempty(subjectId) or SubjectId == subjectId
            | where isempty(decision) or Decision == decision
            | where isempty(cursorId) or Timestamp < cursorTime or (Timestamp == cursorTime and tostring(EventId) < cursorId)
            | order by Timestamp desc, tostring(EventId) desc
            | take lim
            | project Document = tostring(pack_all())
            """;
        return new JsonObject
        {
            ["db"] = adx.Database,
            ["csl"] = csl,
            ["properties"] = new JsonObject
            {
                ["Parameters"] = new JsonObject(parameters.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))),
            },
        };
    }

    /// <summary>
    /// Reads the <c>Document</c> column of the primary result (v1 REST response).
    /// </summary>
    /// <param name="response">Response body.</param>
    /// <returns>Events.</returns>
    public static IEnumerable<AuditEvent> ParseRows(JsonObject? response) =>
        (response?["Tables"]?[0]?["Rows"] as JsonArray ?? [])
            .Select(row => JsonSerializer.Deserialize<AuditEvent>(row![0]!.GetValue<string>(), AuditJson.Options)!);

    /// <summary>
    /// Formats a datetime parameter value.
    /// </summary>
    private static string Kusto(DateTimeOffset value) => $"datetime({value.UtcDateTime:O})";
}
