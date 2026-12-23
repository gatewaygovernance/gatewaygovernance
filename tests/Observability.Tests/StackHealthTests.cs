using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Observability.Core.Health;
using Observability.Tests.Infrastructure;

namespace Observability.Tests;

/// <summary>
/// Stack health: scanner output becomes a report, a report maps to a state, and only a reporter identity may send one.
/// </summary>
public sealed class StackHealthTests(ObservabilityHost host) : IClassFixture<ObservabilityHost>
{
    private const string Trivy = """
        {
          "ArtifactName": "acr.test/mcp-gateway:abc",
          "Metadata": { "RepoDigests": ["acr.test/mcp-gateway@sha256:1234"] },
          "Results": [
            { "Target": "debian 12", "Vulnerabilities": [
              { "VulnerabilityID": "CVE-2026-0001", "PkgName": "openssl", "InstalledVersion": "3.0.1", "FixedVersion": "3.0.9", "Severity": "HIGH", "Title": "fixable" },
              { "VulnerabilityID": "CVE-2026-0002", "PkgName": "zlib", "InstalledVersion": "1.2", "FixedVersion": "", "Severity": "CRITICAL", "Title": "no fix" },
              { "VulnerabilityID": "CVE-2026-0003", "PkgName": "bash", "InstalledVersion": "5.1", "Severity": "LOW" } ] },
            { "Target": "Dockerfile", "Misconfigurations": [
              { "ID": "DS002", "Title": "root user", "Severity": "HIGH", "Status": "FAIL", "Resolution": "add USER" },
              { "ID": "DS005", "Title": "ok", "Severity": "LOW", "Status": "PASS" } ] }
          ]
        }
        """;

    private const string NuGet = """
        { "version": 1, "projects": [ { "path": "a.csproj", "frameworks": [ { "framework": "net10.0",
          "topLevelPackages": [ { "id": "Some.Package", "resolvedVersion": "1.0.0", "vulnerabilities": [ { "severity": "Moderate", "advisoryurl": "https://github.com/advisories/GHSA-aaaa-bbbb-cccc" } ] } ],
          "transitivePackages": [ { "id": "Some.Package", "resolvedVersion": "1.0.0", "vulnerabilities": [ { "severity": "Moderate", "advisoryurl": "https://github.com/advisories/GHSA-aaaa-bbbb-cccc" } ] } ] } ] } ] }
        """;

    private readonly ObservabilityHost _host = host;

    /// <summary>Trivy findings are counted by severity, fixable ones apart, and passed checks are ignored; NuGet advisories count once.</summary>
    [Fact]
    public void Scanners_AreConverted()
    {
        var image = ScanConverters.FromTrivy("mcp-gateway", HealthKinds.Image, Trivy);
        var nuget = ScanConverters.FromNuGet("nuget", NuGet);

        Assert.Equal(new SeverityCounts(1, 2, 0, 1), image.Counts);
        Assert.Equal(new SeverityCounts(0, 2, 0, 0), image.Fixable);
        Assert.Equal("acr.test/mcp-gateway@sha256:1234", image.Reference);
        Assert.Equal("CVE-2026-0002", image.Findings[0].Id);
        Assert.Equal(new SeverityCounts(0, 0, 1, 0), nuget.Counts);
        Assert.Equal("GHSA-aaaa-bbbb-cccc", Assert.Single(nuget.Findings).Id);
    }

    /// <summary>A fixable high fails; an unfixed critical or a stale scan degrades; nothing urgent and recent is healthy.</summary>
    [Fact]
    public void States_FollowTheRules()
    {
        var now = DateTimeOffset.UtcNow;
        HealthComponent Component(SeverityCounts counts, SeverityCounts fixable) => new("c", HealthKinds.Image, null, counts, fixable, []);
        HealthReport Report(HealthComponent c, DateTimeOffset at) => new(1, "ci", at, null, [c]);

        Assert.Equal(HealthState.Failing, HealthReportRules.StateOf(Component(new(0, 1, 0, 0), new(0, 1, 0, 0))));
        Assert.Equal(HealthState.Degraded, HealthReportRules.StateOf(Component(new(1, 0, 0, 0), SeverityCounts.None)));
        Assert.Equal(HealthState.Healthy, HealthReportRules.StateOf(Component(new(0, 0, 3, 9), SeverityCounts.None)));
        Assert.Equal(HealthState.Degraded, HealthReportRules.StateOf(Report(Component(SeverityCounts.None, SeverityCounts.None), now.AddDays(-2)), now));
        Assert.Equal(HealthState.Unknown, HealthReportRules.StateOf(null, now));
    }

    /// <summary>Malformed reports are refused with every problem named.</summary>
    [Fact]
    public void Reports_AreValidated()
    {
        var bad = new HealthReport(2, "Not Valid!", DateTimeOffset.UtcNow.AddDays(1), null,
            [new HealthComponent("", "binary", null, new(-1, 0, 0, 0), SeverityCounts.None, [new HealthFinding("", "severe", "p", null, null, null)])]);

        var problems = string.Join("\n", HealthReportRules.Problems(bad, DateTimeOffset.UtcNow));

        foreach (var expected in new[] { "schemaVersion", "source", "generatedAt", ".name", ".kind", "counts", ".findings" }) Assert.Contains(expected, problems, StringComparison.Ordinal);
    }

    /// <summary>A directory of scans becomes one report, and a misnamed file is refused.</summary>
    [Fact]
    public void ScanDirectory_ReadsByFileName()
    {
        var directory = System.IO.Directory.CreateTempSubdirectory("health-").FullName;
        File.WriteAllText(Path.Combine(directory, "image--mcp-gateway.json"), Trivy);
        File.WriteAllText(Path.Combine(directory, "dependencies--nuget.json"), NuGet);

        var report = ScanDirectory.Read(directory, "ci", "abc123", DateTimeOffset.UtcNow);
        File.WriteAllText(Path.Combine(directory, "gateway.json"), Trivy);

        Assert.Equal(["nuget", "mcp-gateway"], report.Components.Select(c => c.Name));
        Assert.Contains("| mcp-gateway | image | Failing |", ScanDirectory.Markdown(report, DateTimeOffset.UtcNow), StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => ScanDirectory.Read(directory, "ci", null, DateTimeOffset.UtcNow));
        System.IO.Directory.Delete(directory, recursive: true);
    }

    /// <summary>Only the reporter role sends reports; readers see the latest per source; every report is audited.</summary>
    [Fact]
    public async Task Reports_FlowFromReporterToReaders()
    {
        var source = $"cluster-{Guid.NewGuid():N}"[..20];
        var report = new HealthReport(1, source, DateTimeOffset.UtcNow, "abc123", [ScanConverters.FromTrivy("mcp-gateway", HealthKinds.Image, Trivy)]);

        Assert.Equal(HttpStatusCode.Forbidden, (await _host.As("operator", "Observability.Operator").PostAsJsonAsync("/v1/health/reports", report)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _host.As("scanner", "Observability.HealthReporter").PostAsJsonAsync("/v1/health/reports", report with { Source = "BAD" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await _host.As("scanner", "Observability.HealthReporter").PostAsJsonAsync("/v1/health/reports", report)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _host.As("scanner", "Observability.HealthReporter").GetAsync("/v1/health")).StatusCode);

        var health = await _host.As("reader", "Observability.Reader").GetFromJsonAsync<StackHealth>("/v1/health", new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var view = Assert.Single(health!.Sources, s => s.Source == source);
        Assert.Equal(HealthState.Failing, view.State);
        Assert.Equal(HealthState.Failing, health.State);
        Assert.Contains(health.History, p => p.Source == source && p.Fixable.High == 2);
        await _host.AuditEventAsync(e => e.Operation == "health.report" && e.ActorId == "scanner");
    }
}
