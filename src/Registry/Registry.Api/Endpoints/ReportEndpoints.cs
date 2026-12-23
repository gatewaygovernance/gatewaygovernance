using Registry.Api.Application.Reports;

namespace Registry.Api.Endpoints;

/// <summary>
/// Inventory, campaign and governance reports (<c>/v1/reports</c>, RG-F04, RG-A01, MG-O03).
/// </summary>
public static class ReportEndpoints
{
    /// <summary>Default look-ahead for the expiring-agreements report.</summary>
    private const int DefaultExpiryWindowDays = 60;

    /// <summary>
    /// Maps the report endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapReportEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/reports").WithTags("Reports");

        group.MapGet("/summary", async (SummaryReportBuilder builder, CancellationToken ct) =>
            TypedResults.Ok(await builder.BuildAsync(ct)));

        group.MapGet("/completeness", async (CompletenessReportBuilder builder, CancellationToken ct) =>
            TypedResults.Ok(await builder.BuildAsync(ct)));

        group.MapGet("/onboarding-sla", async (OnboardingSlaReportBuilder builder, CancellationToken ct) =>
            TypedResults.Ok(await builder.BuildAsync(ct)));

        group.MapGet("/compliance-evidence", async (ComplianceEvidenceReportBuilder builder, CancellationToken ct) =>
            TypedResults.Ok(await builder.BuildAsync(ct)));

        group.MapGet("/stack-conformance", async (StackConformanceReport report, CancellationToken ct) =>
            TypedResults.Ok(await report.BuildAsync(ct)));
        group.MapGet("/agent-runtime-conformance", async (StackConformanceReport report, CancellationToken ct) =>
            TypedResults.Ok(await report.BuildAgentsAsync(ct)));
        group.MapGet("/expiring-agreements", async (ExpiringAgreementsQuery query, int? withinDays, CancellationToken ct) =>
            TypedResults.Ok(await query.ListAsync(withinDays ?? DefaultExpiryWindowDays, ct)));
    }
}
