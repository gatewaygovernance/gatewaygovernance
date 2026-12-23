using System.Security.Claims;

namespace Observability.Core.Security;

/// <summary>
/// Control-plane roles (ADR-0023 decision 7, OB-O03), shared by the API and the UI so both check the same names.
/// </summary>
public static class ObservabilityRoles
{
    /// <summary>The platform collector: its resource trust marking is honored.</summary>
    public const string Ingest = "Observability.Ingest";

    /// <summary>An agent or MCP server exporting directly: always a workload.</summary>
    public const string IngestWorkload = "Observability.Ingest.Workload";

    /// <summary>Sees the agents the caller sponsors.</summary>
    public const string Reader = "Observability.Reader";

    /// <summary>Sees every agent and changes pack thresholds.</summary>
    public const string Operator = "Observability.Operator";

    /// <summary>Reads captured content, within the scope of Reader or Operator.</summary>
    public const string ContentReader = "Observability.ContentReader";

    /// <summary>Attaches feedback to traces.</summary>
    public const string Feedback = "Observability.Feedback";

    /// <summary>Exports traces as evaluation dataset items.</summary>
    public const string Exporter = "Observability.Exporter";

    /// <summary>Replays a trace against another prompt version or model (OB-F15), within the scope of Reader or Operator and with ContentReader.</summary>
    public const string Replayer = "Observability.Replayer";

    /// <summary>A vulnerability scanner reporting stack health (an application role; it reads nothing).</summary>
    public const string HealthReporter = "Observability.HealthReporter";
}

/// <summary>
/// Authorization policy names.
/// </summary>
public static class ObservabilityPolicies
{
    /// <summary>OTLP ingestion.</summary>
    public const string Ingest = "observability.ingest";

    /// <summary>Reading traces and dashboards.</summary>
    public const string Read = "observability.read";

    /// <summary>Changing pack thresholds and platform reports.</summary>
    public const string Operate = "observability.operate";

    /// <summary>Attaching feedback.</summary>
    public const string Feedback = "observability.feedback";

    /// <summary>Exporting traces.</summary>
    public const string Export = "observability.export";

    /// <summary>Replaying traces.</summary>
    public const string Replay = "observability.replay";

    /// <summary>Reporting a vulnerability scan.</summary>
    public const string ReportHealth = "observability.report-health";
}

/// <summary>
/// Claims helpers.
/// </summary>
public static class ObservabilityClaims
{
    /// <summary>
    /// The caller's subject (<c>oid</c>, else <c>sub</c>).
    /// </summary>
    /// <param name="user">Principal.</param>
    /// <returns>Subject, or <c>null</c>.</returns>
    public static string? Subject(this ClaimsPrincipal user) => user.FindFirst("oid")?.Value ?? user.FindFirst("sub")?.Value;
}
