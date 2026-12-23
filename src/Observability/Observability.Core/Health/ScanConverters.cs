using System.Text.Json.Nodes;

namespace Observability.Core.Health;

/// <summary>
/// Turns scanner output into <see cref="HealthComponent"/>s: Trivy JSON (image, filesystem and configuration scans)
/// and <c>dotnet list package --vulnerable --format json</c>.
/// </summary>
public static class ScanConverters
{
    /// <summary>
    /// Converts a Trivy JSON report.
    /// </summary>
    /// <param name="name">Component name.</param>
    /// <param name="kind">Component kind.</param>
    /// <param name="json">Trivy <c>--format json</c> output.</param>
    /// <returns>The component.</returns>
    public static HealthComponent FromTrivy(string name, string kind, string json)
    {
        var root = JsonNode.Parse(json) ?? throw new FormatException("Empty Trivy report.");
        var findings = new List<HealthFinding>();
        foreach (var result in root["Results"] as JsonArray ?? [])
        {
            foreach (var v in result?["Vulnerabilities"] as JsonArray ?? [])
            {
                findings.Add(new HealthFinding(
                    Text(v?["VulnerabilityID"]) ?? "unknown", HealthSeverities.Normalize(Text(v?["Severity"])), Text(v?["PkgName"]) ?? "unknown",
                    Text(v?["InstalledVersion"]), NullIfEmpty(Text(v?["FixedVersion"])), Clip(Text(v?["Title"]))));
            }

            foreach (var m in result?["Misconfigurations"] as JsonArray ?? [])
            {
                if (Text(m?["Status"]) is { } status && !status.Equals("FAIL", StringComparison.OrdinalIgnoreCase)) continue;
                findings.Add(new HealthFinding(
                    Text(m?["ID"]) ?? "unknown", HealthSeverities.Normalize(Text(m?["Severity"])), Text(result?["Target"]) ?? "configuration",
                    null, Clip(Text(m?["Resolution"])), Clip(Text(m?["Title"]))));
            }
        }

        var reference = Text(root["ArtifactName"]);
        if (root["Metadata"]?["RepoDigests"] is JsonArray { Count: > 0 } digests) reference = Text(digests[0]) ?? reference;
        return Component(name, kind, reference, findings);
    }

    /// <summary>
    /// Converts <c>dotnet list package --vulnerable --include-transitive --format json</c>. A vulnerable NuGet package
    /// is counted as fixable: the advisory names patched versions.
    /// </summary>
    /// <param name="name">Component name.</param>
    /// <param name="json">The command's output.</param>
    /// <returns>The component.</returns>
    public static HealthComponent FromNuGet(string name, string json)
    {
        var root = JsonNode.Parse(json) ?? throw new FormatException("Empty NuGet report.");
        var findings = new Dictionary<(string Id, string Package), HealthFinding>();
        foreach (var framework in (root["projects"] as JsonArray ?? []).SelectMany(p => p?["frameworks"] as JsonArray ?? []))
        {
            var packages = (framework?["topLevelPackages"] as JsonArray ?? []).Concat(framework?["transitivePackages"] as JsonArray ?? []);
            foreach (var package in packages)
            {
                var id = Text(package?["id"]) ?? "unknown";
                foreach (var v in package?["vulnerabilities"] as JsonArray ?? [])
                {
                    var advisory = Text(v?["advisoryurl"]) ?? "unknown";
                    findings.TryAdd((advisory, id), new HealthFinding(
                        AdvisoryId(advisory), HealthSeverities.Normalize(Text(v?["severity"])), id, Text(package?["resolvedVersion"]), "see advisory", advisory));
                }
            }
        }

        return Component(name, HealthKinds.Dependencies, "Directory.Packages.props", findings.Values);
    }

    /// <summary>
    /// Builds a component from all its findings: counts over all, the most severe kept.
    /// </summary>
    /// <param name="name">Name.</param>
    /// <param name="kind">Kind.</param>
    /// <param name="reference">Reference.</param>
    /// <param name="findings">Every finding.</param>
    /// <returns>The component.</returns>
    public static HealthComponent Component(string name, string kind, string? reference, IEnumerable<HealthFinding> findings)
    {
        var all = findings.ToList();
        var top = all.OrderBy(f => HealthSeverities.Rank(f.Severity)).ThenBy(f => f.Fixed is null).ThenBy(f => f.Id, StringComparer.Ordinal)
            .Take(HealthReportRules.MaxFindings).ToList();
        return new HealthComponent(name, kind, Clip(reference), SeverityCounts.Of(all.Select(f => f.Severity)),
            SeverityCounts.Of(all.Where(f => f.Fixed is not null).Select(f => f.Severity)), top);
    }

    private static string AdvisoryId(string url) => url.TrimEnd('/').Split('/')[^1] is { Length: > 0 } last ? last : url;

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var s) ? s : null;

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static string? Clip(string? s) => s is { Length: > HealthReportRules.MaxText } ? s[..HealthReportRules.MaxText] : s;
}
