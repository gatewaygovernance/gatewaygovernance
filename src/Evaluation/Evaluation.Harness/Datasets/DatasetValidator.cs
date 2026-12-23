using Platform.Guardrail.Detectors;

namespace Evaluation.Harness.Datasets;

/// <summary>
/// The result of validating a dataset version.
/// </summary>
/// <param name="Problems">Why the dataset cannot be used; empty when it can.</param>
/// <param name="PhiFindings">Items whose text the detectors flagged, with the finding kinds (never the values).</param>
/// <param name="Agreement">Inter-rater agreement of the SME labels, when the dataset has them.</param>
public sealed record DatasetReport(IReadOnlyList<string> Problems, IReadOnlyDictionary<string, IReadOnlyList<string>> PhiFindings, AgreementReport? Agreement)
{
    /// <summary>Whether the dataset may be used.</summary>
    public bool Usable => Problems.Count == 0;
}

/// <summary>
/// Checks a dataset version before any use (EV-F01, EV-F06, EV-S01, EV-O01, EV-F15, EV-F16):
/// <list type="bullet">
/// <item>every item carries its fields, and ids are unique;</item>
/// <item>the dataset has a named owner and a source;</item>
/// <item>no item contains what looks like live regulated data: the platform's detector packs scan every message and
/// expectation, and any finding refuses the version;</item>
/// <item>only reviewed items run; candidates and synthetic items wait for review;</item>
/// <item>clinical and prior-authorization sets have at least two named SME sign-offs, labels from them, and an
/// inter-rater agreement at or above the minimum.</item>
/// </list>
/// </summary>
public static class DatasetValidator
{
    /// <summary>Lowest acceptable Fleiss' kappa for a clinical set ("substantial agreement").</summary>
    public const double MinimumKappa = 0.6;

    /// <summary>Fewest SME reviewers for a clinical set.</summary>
    public const int MinimumClinicalReviewers = 2;

    /// <summary>
    /// Validates a dataset.
    /// </summary>
    /// <param name="dataset">Dataset.</param>
    /// <param name="detectors">Detector packs (the platform's built-in packs by default).</param>
    /// <returns>The report.</returns>
    public static DatasetReport Validate(Dataset dataset, DetectorCatalog? detectors = null)
    {
        var catalog = detectors ?? new DetectorCatalog();
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(dataset.Owner)) problems.Add("The dataset has no named owner (EV-O01).");
        if (string.IsNullOrWhiteSpace(dataset.Source)) problems.Add("The dataset does not say where its items came from.");
        if (!DatasetKinds.All.Contains(dataset.Kind)) problems.Add($"Unknown dataset kind '{dataset.Kind}'.");
        if (dataset.Items.Count == 0) problems.Add("The dataset has no items.");
        problems.AddRange(dataset.Items.GroupBy(i => i.Id).Where(g => g.Count() > 1).Select(g => $"Item id '{g.Key}' is used more than once."));

        foreach (var item in dataset.Items)
        {
            if (string.IsNullOrWhiteSpace(item.Persona) || string.IsNullOrWhiteSpace(item.Message)) problems.Add($"{item.Id}: persona and message are required.");
            if (item.DataClasses.Count == 0) problems.Add($"{item.Id}: data classes are required (EV-F01).");
            if (item.Review != "approved") problems.Add($"{item.Id}: review is '{item.Review}'; only approved items run (EV-F15, EV-F16).");
            else if (item.Source?.StartsWith(SyntheticGenerator.SourcePrefix, StringComparison.Ordinal) == true && string.IsNullOrWhiteSpace(item.ReviewedBy))
                problems.Add($"{item.Id}: a synthetic item runs only once a named reviewer approved it (EV-F16).");
            if (dataset.Kind == DatasetKinds.Calibration ? item.HumanLabel is null : !HasExpectation(item)) problems.Add($"{item.Id}: no expectation, rubric or human label to score against.");
        }

        var findings = Scan(dataset, catalog);
        problems.AddRange(findings.Select(f => $"{f.Key}: the detectors flagged {string.Join(", ", f.Value)}; items must be de-identified or synthetic (EV-S01)."));

        AgreementReport? agreement = null;
        if (dataset.Validation is { Labels.Count: > 0 } validation) agreement = Agreement.Measure(validation, dataset.Items.Select(i => i.Id));
        if (dataset.Clinical) problems.AddRange(ClinicalProblems(dataset, agreement));
        return new DatasetReport(problems, findings, agreement);
    }

    /// <summary>
    /// Returns whether an item has something to be scored against.
    /// </summary>
    private static bool HasExpectation(EvaluationItem item) =>
        item.Rubric is not null || item.Expect is { Status: not null } or { Reason: not null } or { Answer: not null } or { Pattern: not null } or { Schema: not null } or { Number: not null }
        || item.Expect.Contains.Count > 0 || item.Expect.Tools.Count > 0 || item.Expect.Forbidden.Count > 0;

    /// <summary>
    /// Scans every item's text with the detector packs.
    /// </summary>
    private static Dictionary<string, IReadOnlyList<string>> Scan(Dataset dataset, DetectorCatalog catalog)
    {
        var findings = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var item in dataset.Items)
        {
            var text = string.Join("\n", new[] { item.Message, item.Expect.Answer, item.Expect.Pattern }.Concat(item.Expect.Contains).Concat(item.Expect.Forbidden).OfType<string>());
            var kinds = catalog.Packs.SelectMany(p => catalog.Find(p)!.Detect(text)).Select(s => s.Kind).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            if (kinds.Count > 0) findings[item.Id] = kinds;
        }

        return findings;
    }

    /// <summary>
    /// The SME validation a clinical set needs.
    /// </summary>
    private static IEnumerable<string> ClinicalProblems(Dataset dataset, AgreementReport? agreement)
    {
        var reviewers = dataset.Validation?.Reviewers ?? [];
        if (reviewers.Count < MinimumClinicalReviewers) yield return $"A clinical dataset needs at least {MinimumClinicalReviewers} named SME sign-offs (EV-F06).";
        if (agreement is null)
        {
            yield return "A clinical dataset needs every reviewer's labels, so agreement can be measured (EV-F06).";
            yield break;
        }

        if (agreement.UnlabelledItems.Count > 0) yield return $"Items without a label from every reviewer: {string.Join(", ", agreement.UnlabelledItems)}.";
        if (agreement.Kappa < MinimumKappa) yield return $"Inter-rater agreement (Fleiss' kappa {agreement.Kappa:0.00}) is below {MinimumKappa:0.00}.";
        if (agreement.Disputed.Count > 0) yield return $"Items the reviewers rejected: {string.Join(", ", agreement.Disputed)}.";
    }
}
