namespace Platform.Security.Injection;

/// <summary>
/// A rule match. Only the rule id, category and position are reported; the matched text is never copied, so findings
/// can be logged and audited without leaking content.
/// </summary>
/// <param name="RuleId">Matched rule id.</param>
/// <param name="Category">Attack category.</param>
/// <param name="Index">Character offset of the match.</param>
/// <param name="Length">Match length.</param>
public sealed record InjectionFinding(string RuleId, string Category, int Index, int Length);

/// <summary>
/// Result of scanning one text.
/// </summary>
/// <param name="Score">Sum of matched rule weights (each rule counted once).</param>
/// <param name="Threshold">Threshold the score was compared with.</param>
/// <param name="Findings">All matches.</param>
public sealed record InjectionScanResult(int Score, int Threshold, IReadOnlyList<InjectionFinding> Findings)
{
    /// <summary>
    /// Whether the score reached the threshold.
    /// </summary>
    public bool IsSuspicious => Score >= Threshold;

    /// <summary>
    /// Distinct rule ids that matched, for audit records and error messages.
    /// </summary>
    public IReadOnlyList<string> RuleIds => Findings.Select(f => f.RuleId).Distinct().Order().ToList();
}
