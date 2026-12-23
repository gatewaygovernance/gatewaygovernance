namespace Evaluation.Harness.Datasets;

/// <summary>
/// Inter-rater agreement of an SME validation (EV-F06).
/// </summary>
/// <param name="Raters">Reviewers who labelled.</param>
/// <param name="Items">Items every reviewer labelled.</param>
/// <param name="PercentAgreement">Share of items on which every reviewer agreed.</param>
/// <param name="Kappa">Fleiss' kappa (1 when every label is the same, since agreement cannot then be chance).</param>
/// <param name="UnlabelledItems">Items some reviewer did not label.</param>
/// <param name="Disputed">Items at least one reviewer labelled incorrect.</param>
public sealed record AgreementReport(int Raters, int Items, double PercentAgreement, double Kappa, IReadOnlyList<string> UnlabelledItems, IReadOnlyList<string> Disputed);

/// <summary>
/// Measures agreement between reviewers' pass/fail labels with Fleiss' kappa, which handles any number of raters.
/// </summary>
public static class Agreement
{
    /// <summary>
    /// Measures a validation's agreement.
    /// </summary>
    /// <param name="validation">Labels.</param>
    /// <param name="itemIds">The dataset's item ids.</param>
    /// <returns>The report.</returns>
    public static AgreementReport Measure(DatasetValidation validation, IEnumerable<string> itemIds)
    {
        var raters = validation.Reviewers.Select(r => r.Name).ToList();
        if (raters.Count == 0) raters = [.. validation.Labels.Values.SelectMany(l => l.Keys).Distinct(StringComparer.Ordinal)];
        var ids = itemIds.ToList();
        var unlabelled = ids.Where(id => !validation.Labels.TryGetValue(id, out var labels) || raters.Any(r => !labels.ContainsKey(r))).ToList();
        var rows = ids.Except(unlabelled).Select(id => raters.Select(r => validation.Labels[id][r]).ToList()).ToList();
        var disputed = ids.Except(unlabelled).Where(id => validation.Labels[id].Values.Any(v => !v)).ToList();
        if (rows.Count == 0 || raters.Count < 2) return new AgreementReport(raters.Count, rows.Count, rows.Count == 0 ? 0 : 1, rows.Count == 0 ? 0 : 1, unlabelled, disputed);

        var n = raters.Count;
        var unanimous = rows.Count(r => r.All(v => v) || r.All(v => !v));
        var perItem = rows.Select(r =>
        {
            var yes = r.Count(v => v);
            var no = n - yes;
            return (yes * (yes - 1.0) + no * (no - 1.0)) / (n * (n - 1.0));
        }).ToList();
        var observed = perItem.Average();
        var pYes = rows.Sum(r => r.Count(v => v)) / (double)(rows.Count * n);
        var expected = (pYes * pYes) + ((1 - pYes) * (1 - pYes));
        var kappa = expected >= 1 ? 1 : (observed - expected) / (1 - expected);
        return new AgreementReport(n, rows.Count, unanimous / (double)rows.Count, kappa, unlabelled, disputed);
    }
}
