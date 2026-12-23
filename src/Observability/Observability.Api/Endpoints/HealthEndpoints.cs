using System.Security.Claims;
using Observability.Api.Security;
using Observability.Core.Health;
using Observability.Core.Security;
using Platform.Audit;

namespace Observability.Api.Endpoints;

/// <summary>
/// Stack health (docs/operations/stack-health.md): scanners report what they found in the images, dependencies and
/// configuration of the stack; operators and readers see the result.
/// </summary>
public static class HealthEndpoints
{
    /// <summary>Largest report accepted, in bytes.</summary>
    public const long MaxReportBytes = 4 * 1024 * 1024;

    /// <summary>
    /// Maps the endpoints.
    /// </summary>
    /// <param name="app">Application.</param>
    public static void MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/health/reports", ReportAsync).RequireAuthorization(ObservabilityPolicies.ReportHealth).WithTags("Stack health")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxReportBytes));
        app.MapGet("/v1/health", HealthAsync).RequireAuthorization(ObservabilityPolicies.Read).WithTags("Stack health");
    }

    /// <summary>
    /// Stores a scan report after validating it, and audits who reported it.
    /// </summary>
    private static async Task<IResult> ReportAsync(
        HealthReport report, ClaimsPrincipal user, IHealthReportStore store, AccessAudit audit, TimeProvider clock, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var problems = HealthReportRules.Problems(report, now).ToList();
        if (problems.Count > 0) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["report"] = [.. problems] });
        if (!audit.Record(user, AccessAudit.HealthReport, AuditDecisions.Allow, criteria: report.Source)) return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var stored = new StoredHealthReport(Guid.NewGuid(), now, user.Subject() ?? "unknown", report);
        await store.SaveAsync(stored, cancellationToken);
        return TypedResults.Created($"/v1/health", new { stored.Id, State = HealthReportRules.StateOf(report, now) });
    }

    /// <summary>
    /// The stack health page's data.
    /// </summary>
    private static async Task<IResult> HealthAsync(IHealthReportStore store, TimeProvider clock, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return TypedResults.Ok(StackHealth.From(await store.LatestAsync(cancellationToken), await store.HistoryAsync(now.AddDays(-30), cancellationToken), now));
    }
}
