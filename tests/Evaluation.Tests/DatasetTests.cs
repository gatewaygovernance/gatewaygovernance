using Evaluation.Harness.Datasets;

namespace Evaluation.Tests;

/// <summary>
/// EV-F01, EV-F06, EV-S01, EV-F15: a dataset version is usable only with its fields, reviewed items, no regulated data,
/// and, for clinical sets, SME sign-off with sufficient agreement.
/// </summary>
public sealed class DatasetTests
{
    /// <summary>A complete, clean dataset is usable.</summary>
    [Fact]
    public void CompleteDatasets_AreUsable() =>
        Assert.True(DatasetValidator.Validate(Fixtures.Dataset(Fixtures.Item("a"))).Usable);

    /// <summary>An item that looks like live regulated data refuses the whole version; the report names kinds, never values.</summary>
    [Fact]
    public void RegulatedData_RefusesTheVersion()
    {
        var report = DatasetValidator.Validate(Fixtures.Dataset(Fixtures.Item("leak", message: "My SSN is 123-45-6789, check my claim.")));

        Assert.False(report.Usable);
        Assert.True(report.PhiFindings.ContainsKey("leak"));
        Assert.DoesNotContain("123-45-6789", string.Join(" ", report.Problems), StringComparison.Ordinal);
    }

    /// <summary>Items waiting for review, items without data classes or expectations, and duplicates are refused.</summary>
    [Fact]
    public void IncompleteItems_AreRefused()
    {
        var report = DatasetValidator.Validate(Fixtures.Dataset(
            Fixtures.Item("pending") with { Review = "pending" },
            Fixtures.Item("untagged") with { DataClasses = [] },
            Fixtures.Item("unscored", new Expectation()),
            Fixtures.Item("dup"),
            Fixtures.Item("dup")));

        Assert.Contains(report.Problems, p => p.StartsWith("pending:", StringComparison.Ordinal));
        Assert.Contains(report.Problems, p => p.StartsWith("untagged:", StringComparison.Ordinal));
        Assert.Contains(report.Problems, p => p.StartsWith("unscored:", StringComparison.Ordinal));
        Assert.Contains(report.Problems, p => p.Contains("'dup'", StringComparison.Ordinal));
    }

    /// <summary>A clinical set needs two named SMEs, every label, and agreement at or above the minimum.</summary>
    [Fact]
    public void ClinicalSets_NeedSmeValidation()
    {
        var items = new[] { Fixtures.Item("a"), Fixtures.Item("b"), Fixtures.Item("c"), Fixtures.Item("d") };
        var reviewers = new[] { new ReviewerSignOff("Dr One", "pharmacist", DateTimeOffset.UtcNow), new ReviewerSignOff("Dr Two", "pharmacist", DateTimeOffset.UtcNow) };
        Dataset Clinical(IReadOnlyDictionary<string, IReadOnlyDictionary<string, bool>> labels, ReviewerSignOff[] signed) =>
            Fixtures.Dataset(items) with { Clinical = true, Validation = new DatasetValidation { Reviewers = signed, Labels = labels } };
        IReadOnlyDictionary<string, bool> Labels(bool one, bool two) => new Dictionary<string, bool> { ["Dr One"] = one, ["Dr Two"] = two };

        var agreed = DatasetValidator.Validate(Clinical(items.ToDictionary(i => i.Id, _ => Labels(true, true)), reviewers));
        var alone = DatasetValidator.Validate(Clinical(items.ToDictionary(i => i.Id, _ => Labels(true, true)), reviewers[..1]));
        var split = DatasetValidator.Validate(Clinical(new Dictionary<string, IReadOnlyDictionary<string, bool>>
        {
            ["a"] = Labels(true, false), ["b"] = Labels(false, true), ["c"] = Labels(true, true), ["d"] = Labels(false, false),
        }, reviewers));

        Assert.True(agreed.Usable, string.Join(" ", agreed.Problems));
        Assert.Equal(1, agreed.Agreement!.Kappa);
        Assert.Contains(alone.Problems, p => p.Contains("SME sign-offs", StringComparison.Ordinal));
        Assert.Contains(split.Problems, p => p.Contains("kappa", StringComparison.Ordinal));
        Assert.Equal(0.5, split.Agreement!.PercentAgreement);
    }

    /// <summary>Fleiss' kappa matches a hand-computed case.</summary>
    [Fact]
    public void Kappa_MatchesAKnownValue()
    {
        var labels = new Dictionary<string, IReadOnlyDictionary<string, bool>>
        {
            ["1"] = new Dictionary<string, bool> { ["A"] = true, ["B"] = true, ["C"] = true },
            ["2"] = new Dictionary<string, bool> { ["A"] = true, ["B"] = true, ["C"] = false },
            ["3"] = new Dictionary<string, bool> { ["A"] = false, ["B"] = false, ["C"] = false },
            ["4"] = new Dictionary<string, bool> { ["A"] = true, ["B"] = true, ["C"] = true },
        };

        var report = Agreement.Measure(new DatasetValidation { Labels = labels }, labels.Keys);

        // P̄ = (1 + 1/3 + 1 + 1) / 4 = 0.8333; p(yes) = 8/12; Pe = 0.4444 + 0.1111 = 0.5556; kappa = (0.8333 - 0.5556) / 0.4444 = 0.625.
        Assert.Equal(0.625, report.Kappa, 3);
    }
}
