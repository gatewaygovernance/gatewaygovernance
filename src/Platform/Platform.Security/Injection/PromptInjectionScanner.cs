using System.Text.RegularExpressions;

namespace Platform.Security.Injection;

/// <summary>
/// Scores text against prompt-injection heuristics. Fast, deterministic and content-free in its output: suitable for
/// both registration-time screening of tool descriptions and response-path inspection of tool results.
/// </summary>
/// <param name="rules">Rules to apply; defaults to <see cref="DefaultInjectionRules.All"/>.</param>
public sealed class PromptInjectionScanner(IReadOnlyList<InjectionRule>? rules = null)
{
    /// <summary>
    /// Threshold for screening tool metadata: any single heuristic match is suspicious.
    /// </summary>
    public const int StrictThreshold = 1;

    /// <summary>
    /// Default threshold for tool results: one strong signal, or several weak ones.
    /// </summary>
    public const int DefaultThreshold = 6;

    /// <summary>Longest input scanned; longer text is scanned in full only up to this length and flagged.</summary>
    public const int MaxScanLength = 1_000_000;

    private readonly IReadOnlyList<InjectionRule> _rules = rules ?? DefaultInjectionRules.All;

    /// <summary>
    /// Scans text and returns its score and findings.
    /// </summary>
    /// <param name="text">Text to scan.</param>
    /// <param name="threshold">Score at which the text is considered suspicious.</param>
    /// <returns>The scan result.</returns>
    public InjectionScanResult Scan(string? text, int threshold = DefaultThreshold)
    {
        if (string.IsNullOrEmpty(text)) return new InjectionScanResult(0, threshold, []);

        var input = text.Length > MaxScanLength ? text[..MaxScanLength] : text;
        var findings = new List<InjectionFinding>();
        var score = 0;

        foreach (var rule in _rules)
        {
            var matches = Matches(rule, input);
            if (matches.Count == 0) continue;

            score += rule.Weight;
            findings.AddRange(matches.Select(m => new InjectionFinding(rule.Id, rule.Category, m.Index, m.Length)));
        }

        if (text.Length > MaxScanLength)
        {
            findings.Add(new InjectionFinding("scan.truncated", "scan-limit", MaxScanLength, text.Length - MaxScanLength));
            score += threshold;
        }

        return new InjectionScanResult(score, threshold, findings);
    }

    /// <summary>
    /// Runs one rule. A regex timeout is treated as a match (fail closed): pathological input is itself suspicious.
    /// </summary>
    private static IReadOnlyList<Match> Matches(InjectionRule rule, string input)
    {
        try
        {
            return rule.Pattern.Matches(input).ToList();
        }
        catch (RegexMatchTimeoutException)
        {
            return [Match.Empty];
        }
    }
}
