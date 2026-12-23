using System.Text.RegularExpressions;
using Platform.Controls.Catalog;

namespace Platform.UnitTests.Controls;

/// <summary>
/// The control catalog (ADR-0029): every NIST reference exists, former ids resolve, and the published mapping says the
/// same as the code.
/// </summary>
public sealed partial class ControlCatalogTests
{
    private static readonly IReadOnlyList<CatalogEntry> All = [.. ControlCatalog.Controls, .. ControlCatalog.Protections];

    /// <summary>Every reference is an active control of the vendored SP 800-53 release.</summary>
    [Fact]
    public void NistReferences_Exist()
    {
        var valid = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Controls", "nist-800-53-ids.txt"))
            .Where(l => !l.StartsWith('#')).SelectMany(l => l.Split(' ')).ToHashSet(StringComparer.Ordinal);

        Assert.All(All, e => Assert.NotEmpty(e.References));
        Assert.All(All.SelectMany(e => e.References), id => Assert.Contains(id, valid));
    }

    /// <summary>The mapping page lists the same keys, former ids, references and fit as the catalog.</summary>
    [Fact]
    public void PublishedMapping_MatchesTheCatalog()
    {
        var rows = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "control-mapping.md"))
            .Select(l => MappingRow().Match(l)).Where(m => m.Success)
            .Select(m => (
                Key: m.Groups["key"].Value,
                Former: QuotedId().Matches(m.Groups["former"].Value).Select(i => i.Groups[1].Value).ToList(),
                Primary: m.Groups["nist"].Value,
                Fit: m.Groups["fit"].Value,
                Related: m.Groups["related"].Success ? m.Groups["related"].Value : "None"))
            .ToList();

        Assert.Equal(All.Select(e => e.Key).Order(), rows.Select(r => r.Key).Distinct().Order());
        Assert.All(rows, row =>
        {
            var entry = ControlCatalog.Find(row.Key)!;
            Assert.Equal(entry.Fit.ToString(), row.Fit);
            Assert.Equal(entry.References, row.Related == "None" ? [row.Primary] : [row.Primary, .. row.Related.Split(", ")]);
        });
        Assert.All(All, e => Assert.Equal(e.FormerIds.Order(), rows.Where(r => r.Key == e.Key).SelectMany(r => r.Former).Order()));
    }

    /// <summary>Former ids resolve to their key; merged controls share one; unknown ids pass through unchanged.</summary>
    [Fact]
    public void FormerIds_Resolve()
    {
        Assert.Equal(ControlKeys.RateLimits, ControlCatalog.Canonical("MG-05"));
        Assert.Equal(ControlKeys.RateLimits, ControlCatalog.Canonical("PL-03"));
        Assert.Equal(ControlKeys.RateLimits, ControlCatalog.Canonical(ControlKeys.RateLimits));
        Assert.Equal("XX-1", ControlCatalog.Canonical("XX-1"));
        Assert.True(ControlCatalog.IsControl("MG-05"));
        Assert.False(ControlCatalog.IsControl("XX-1"));
        Assert.False(ControlCatalog.IsControl(ProtectionKeys.CallAudit));
    }

    /// <summary>A mapping row: former ids, key, primary control, fit, reason and, for switchable controls, related ones.</summary>
    [GeneratedRegex(@"^\| (?<former>`[A-Z]{2}-[^|]*) \| `(?<key>[a-z0-9-]+)`[^|]* \| (?<nist>[A-Z]{2}-\d+(\(\d+\))?) [^|]*\| (?<fit>Exact|Partial|Broad) \| [^|]* \|( (?<related>[^|]+) \|)?$")]
    private static partial Regex MappingRow();

    /// <summary>An id in backticks.</summary>
    [GeneratedRegex("`([^`]+)`")]
    private static partial Regex QuotedId();
}
