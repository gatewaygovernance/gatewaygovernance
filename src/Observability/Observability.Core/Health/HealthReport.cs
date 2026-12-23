namespace Observability.Core.Health;

/// <summary>
/// One vulnerability scan of the stack (docs/operations/stack-health.md): what was scanned, when, and what was found.
/// Produced by tools/StackHealth.Reporter in CI (the source tree and the built images) and in the cluster (the images
/// actually running), and shown on the control plane's stack health page.
/// </summary>
/// <param name="SchemaVersion">Report format version (<see cref="CurrentSchemaVersion"/>).</param>
/// <param name="Source">Where the scan ran, e.g. <c>ci</c> or <c>cluster-prod</c>.</param>
/// <param name="GeneratedAt">When the scan finished.</param>
/// <param name="Commit">Source commit scanned, when known.</param>
/// <param name="Components">Scanned components.</param>
public sealed record HealthReport(int SchemaVersion, string Source, DateTimeOffset GeneratedAt, string? Commit, IReadOnlyList<HealthComponent> Components)
{
    /// <summary>The format this version writes and reads.</summary>
    public const int CurrentSchemaVersion = 1;
}

/// <summary>
/// A scanned component: a container image, a dependency set (NuGet), or deployment configuration.
/// </summary>
/// <param name="Name">Component name, e.g. <c>mcp-gateway</c> or <c>cert-manager-controller</c>.</param>
/// <param name="Kind">One of <see cref="HealthKinds"/>.</param>
/// <param name="Reference">What was scanned: an image reference with digest, a path, a lock file.</param>
/// <param name="Counts">Findings by severity.</param>
/// <param name="Fixable">Findings with a fix available, by severity.</param>
/// <param name="Findings">The most severe findings, at most <see cref="HealthReportRules.MaxFindings"/>.</param>
public sealed record HealthComponent(string Name, string Kind, string? Reference, SeverityCounts Counts, SeverityCounts Fixable, IReadOnlyList<HealthFinding> Findings);

/// <summary>
/// Counts by severity.
/// </summary>
/// <param name="Critical">Critical.</param>
/// <param name="High">High.</param>
/// <param name="Medium">Medium.</param>
/// <param name="Low">Low.</param>
public sealed record SeverityCounts(int Critical, int High, int Medium, int Low)
{
    /// <summary>No findings.</summary>
    public static readonly SeverityCounts None = new(0, 0, 0, 0);

    /// <summary>Sum of two counts.</summary>
    /// <param name="a">First.</param>
    /// <param name="b">Second.</param>
    /// <returns>The sum.</returns>
    public static SeverityCounts operator +(SeverityCounts a, SeverityCounts b) =>
        new(a.Critical + b.Critical, a.High + b.High, a.Medium + b.Medium, a.Low + b.Low);

    /// <summary>
    /// Counts the given severities.
    /// </summary>
    /// <param name="severities">Severities (any case; unknown values are not counted).</param>
    /// <returns>The counts.</returns>
    public static SeverityCounts Of(IEnumerable<string> severities)
    {
        var list = severities.Select(HealthSeverities.Normalize).ToList();
        return new(list.Count(s => s == HealthSeverities.Critical), list.Count(s => s == HealthSeverities.High),
            list.Count(s => s == HealthSeverities.Medium), list.Count(s => s == HealthSeverities.Low));
    }
}

/// <summary>
/// One finding.
/// </summary>
/// <param name="Id">Advisory or check id (CVE, GHSA, a misconfiguration id).</param>
/// <param name="Severity">One of <see cref="HealthSeverities"/>.</param>
/// <param name="Package">Affected package, or the configuration target.</param>
/// <param name="Installed">Installed version.</param>
/// <param name="Fixed">Version (or resolution) that fixes it; <c>null</c> when there is none yet.</param>
/// <param name="Title">Short description.</param>
public sealed record HealthFinding(string Id, string Severity, string Package, string? Installed, string? Fixed, string? Title);

/// <summary>
/// Component kinds.
/// </summary>
public static class HealthKinds
{
    /// <summary>A container image.</summary>
    public const string Image = "image";

    /// <summary>Application dependencies (NuGet packages, direct and transitive).</summary>
    public const string Dependencies = "dependencies";

    /// <summary>Deployment configuration (Dockerfiles, Helm charts, manifests, ARM).</summary>
    public const string Configuration = "configuration";

    /// <summary>Every kind.</summary>
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Image, Dependencies, Configuration };
}

/// <summary>
/// Severities, from most to least severe.
/// </summary>
public static class HealthSeverities
{
    /// <summary>Critical.</summary>
    public const string Critical = "critical";

    /// <summary>High.</summary>
    public const string High = "high";

    /// <summary>Medium (NuGet calls it moderate).</summary>
    public const string Medium = "medium";

    /// <summary>Low.</summary>
    public const string Low = "low";

    /// <summary>Unknown or unrated.</summary>
    public const string Unknown = "unknown";

    /// <summary>Every severity, most severe first.</summary>
    public static readonly IReadOnlyList<string> Ordered = [Critical, High, Medium, Low, Unknown];

    /// <summary>
    /// Maps a scanner's severity to ours.
    /// </summary>
    /// <param name="severity">Scanner severity.</param>
    /// <returns>The normalized severity.</returns>
    public static string Normalize(string? severity) => severity?.Trim().ToLowerInvariant() switch
    {
        "critical" => Critical,
        "high" => High,
        "medium" or "moderate" => Medium,
        "low" => Low,
        _ => Unknown,
    };

    /// <summary>
    /// Sort rank, 0 for critical.
    /// </summary>
    /// <param name="severity">Normalized severity.</param>
    /// <returns>The rank.</returns>
    public static int Rank(string severity)
    {
        for (var i = 0; i < Ordered.Count; i++) if (Ordered[i] == severity) return i;
        return Ordered.Count;
    }
}
