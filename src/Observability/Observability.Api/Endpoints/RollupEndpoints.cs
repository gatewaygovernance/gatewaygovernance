using System.Security.Claims;
using Microsoft.Extensions.Options;
using Observability.Api.Security;
using Observability.Core.Directory;
using Observability.Core.Ingestion;
using Observability.Core.Security;
using Observability.Core.Storage;

namespace Observability.Api.Endpoints;

/// <summary>
/// One roll-up group (OB-F09, OB-I05).
/// </summary>
/// <param name="Key">Group key (sponsor id, theme, tier or regulated flag).</param>
/// <param name="Agents">Agents in the group with traffic.</param>
/// <param name="Traces">Traces.</param>
/// <param name="ErrorRate">Share of traces with an error.</param>
/// <param name="GuardrailBlocks">Guardrail blocks.</param>
/// <param name="HandoffRate">Share of traces handed to a person.</param>
/// <param name="Cost">Model cost.</param>
public sealed record RollupGroup(string Key, int Agents, long Traces, double ErrorRate, long GuardrailBlocks, double HandoffRate, decimal Cost);

/// <summary>
/// Storage per agent with its estimated monthly cost (OB-O04, CP-O02).
/// </summary>
/// <param name="AgentId">Agent, or <c>null</c> for unattributed traces.</param>
/// <param name="Spans">Spans.</param>
/// <param name="Bytes">Stored bytes.</param>
/// <param name="MonthlyCost">Estimated monthly storage cost.</param>
public sealed record StorageLine(Guid? AgentId, long Spans, long Bytes, decimal MonthlyCost);

/// <summary>
/// Roll-ups for sponsors and governance leads, grouped by registry metadata, and the storage report.
/// </summary>
public static class RollupEndpoints
{
    private static readonly Dictionary<string, Func<AgentProfile, string>> Groupings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sponsor"] = a => a.SponsorId.ToString(),
        ["theme"] = a => a.BusinessTheme ?? a.BusinessThemeId.ToString(),
        ["tier"] = a => a.RiskTier.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["regulated"] = a => a.HandlesRegulatedData ? "regulated" : "not-regulated",
    };

    /// <summary>
    /// Maps the endpoints.
    /// </summary>
    /// <param name="app">Application.</param>
    public static void MapRollupEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/rollups", RollupAsync).RequireAuthorization(ObservabilityPolicies.Read).WithTags("Roll-ups");
        app.MapGet("/v1/reports/storage", StorageAsync).RequireAuthorization(ObservabilityPolicies.Operate).WithTags("Reports");
    }

    /// <summary>
    /// Totals per group over the last hours, over the agents the caller may see.
    /// </summary>
    private static async Task<IResult> RollupAsync(
        string? groupBy, int? hours, ClaimsPrincipal user, ViewerScope scope, IAgentDirectory directory, IObservabilityStore store, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (!Groupings.TryGetValue(groupBy ?? "theme", out var key)) return TypedResults.BadRequest($"groupBy must be one of {string.Join(", ", Groupings.Keys)}.");
        var visible = await scope.AgentsAsync(user, cancellationToken);
        var agents = (await directory.AgentsAsync(cancellationToken)).Where(a => visible is null || visible.Contains(a.Id)).ToDictionary(a => a.Id);
        var now = clock.GetUtcNow();
        var totals = (await store.TotalsAsync(now.AddHours(-Math.Clamp(hours ?? 24, 1, 24 * 31)), now, cancellationToken)).Where(t => agents.ContainsKey(t.AgentId));
        return TypedResults.Ok(totals.GroupBy(t => key(agents[t.AgentId])).Select(g =>
        {
            var traces = g.Sum(t => t.Traces);
            return new RollupGroup(g.Key, g.Count(), traces, traces == 0 ? 0 : (double)g.Sum(t => t.ErrorTraces) / traces, g.Sum(t => t.GuardrailBlocks),
                traces == 0 ? 0 : (double)g.Sum(t => t.HandoffTraces) / traces, g.Sum(t => t.Cost));
        }).OrderBy(g => g.Key, StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// Stored bytes and estimated monthly cost per agent.
    /// </summary>
    private static async Task<IResult> StorageAsync(IObservabilityStore store, IOptions<ObservabilityOptions> options, CancellationToken cancellationToken)
    {
        var price = options.Value.StoragePricePerGbMonth;
        return TypedResults.Ok(new
        {
            retention = new { auditDays = options.Value.AuditRetentionDays, debugDays = options.Value.DebugRetentionDays, contentDays = options.Value.ContentRetentionDays },
            agents = (await store.StorageAsync(cancellationToken)).Select(s => new StorageLine(s.AgentId, s.Spans, s.Bytes, decimal.Round(s.Bytes / 1_073_741_824m * price, 6))).ToList(),
        });
    }
}
