using System.Text.RegularExpressions;
using Platform.Guardrail.Detectors;

namespace Platform.Guardrail.Safety;

/// <summary>
/// A content-safety rule defined in configuration: a pattern and the weight its match adds to a category.
/// </summary>
public sealed class SafetyRuleSettings
{
    /// <summary>Category, built-in or new.</summary>
    public string Category { get; set; } = string.Empty;

    /// <summary>Rule id, for review and evaluation reports.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Regular expression, matched without regard to case.</summary>
    public string Pattern { get; set; } = string.Empty;

    /// <summary>Weight from 0 to 1.</summary>
    public double Weight { get; set; }
}

/// <summary>
/// One compiled rule.
/// </summary>
/// <param name="Category">Category.</param>
/// <param name="Id">Rule id.</param>
/// <param name="Pattern">Pattern.</param>
/// <param name="Weight">Weight from 0 to 1.</param>
public sealed record SafetyRule(string Category, string Id, Regex Pattern, double Weight)
{
    /// <summary>
    /// Compiles a rule with the guardrail's standard options and timeout, ignoring case.
    /// </summary>
    /// <param name="category">Category.</param>
    /// <param name="id">Rule id.</param>
    /// <param name="pattern">Pattern.</param>
    /// <param name="weight">Weight from 0 to 1.</param>
    /// <returns>The rule.</returns>
    /// <exception cref="InvalidOperationException">When a field is missing, the weight is out of range or the pattern is invalid.</exception>
    public static SafetyRule Create(string category, string id, string pattern, double weight)
    {
        if (string.IsNullOrWhiteSpace(category) || string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(pattern)) throw new InvalidOperationException($"Content-safety rule '{id}' needs a category, an id and a pattern.");
        if (weight is <= 0 or > 1) throw new InvalidOperationException($"Content-safety rule '{id}' has weight {weight}; it must be above 0 and at most 1.");
        try
        {
            return new SafetyRule(category, id, new Regex(pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase, PatternDetector.MatchTimeout), weight);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException($"Content-safety rule '{id}' has an invalid pattern: {ex.Message}", ex);
        }
    }
}

/// <summary>
/// The built-in content-safety classifier: weighted pattern rules, deterministic and dependency-free. A category's
/// score in a text combines the weights of the rules that matched (<c>1 - Π(1 - w)</c>), so several weak signals add up
/// while one strong signal decides alone; every matched span reports the category's score. A pattern that times out
/// scores its category 1 over the whole text, so pathological input fails closed. Configured rules add to the built-in
/// ones and may define new categories.
/// </summary>
public sealed class RuleSafetyClassifier : IContentSafetyClassifier
{
    private readonly IReadOnlyList<SafetyRule> _rules;

    /// <summary>
    /// Creates the classifier.
    /// </summary>
    /// <param name="configured">Rules from configuration, added to <see cref="BuiltInSafetyRules.All"/>.</param>
    /// <exception cref="InvalidOperationException">When a configured rule is invalid or reuses an id.</exception>
    public RuleSafetyClassifier(IEnumerable<SafetyRuleSettings>? configured = null)
    {
        _rules = [.. BuiltInSafetyRules.All, .. (configured ?? []).Select(r => SafetyRule.Create(r.Category, r.Id, r.Pattern, r.Weight))];
        var duplicate = _rules.GroupBy(r => r.Id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null) throw new InvalidOperationException($"Content-safety rule '{duplicate.Key}' is defined more than once.");
        Categories = _rules.Select(r => r.Category).ToHashSet(StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public IReadOnlyCollection<string> Categories { get; }

    /// <inheritdoc />
    public Task<IReadOnlyList<SafetySignal>> ClassifyAsync(string text, IReadOnlyCollection<string> categories, CancellationToken cancellationToken) =>
        Task.FromResult(Classify(text, categories));

    /// <summary>
    /// Scores text synchronously.
    /// </summary>
    /// <param name="text">Text.</param>
    /// <param name="categories">Categories to score.</param>
    /// <returns>Signals.</returns>
    public IReadOnlyList<SafetySignal> Classify(string text, IReadOnlyCollection<string> categories)
    {
        var signals = new List<SafetySignal>();
        foreach (var category in categories)
        {
            var spans = new List<(int Start, int Length)>();
            var unmatched = 1.0;
            foreach (var rule in _rules.Where(r => r.Category == category))
            {
                try
                {
                    var matches = rule.Pattern.Matches(text);
                    if (matches.Count == 0) continue;
                    unmatched *= 1 - rule.Weight;
                    spans.AddRange(matches.Select(m => (m.Index, m.Length)));
                }
                catch (RegexMatchTimeoutException)
                {
                    unmatched = 0;
                    spans.Add((0, text.Length));
                }
            }

            var score = Math.Round(1 - unmatched, 4);
            signals.AddRange(spans.Select(s => new SafetySignal(category, s.Start, s.Length, score)));
        }

        return signals;
    }
}
