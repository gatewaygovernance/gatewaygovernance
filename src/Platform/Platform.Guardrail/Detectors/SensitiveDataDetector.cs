using System.Text.RegularExpressions;

namespace Platform.Guardrail.Detectors;

/// <summary>
/// A span of sensitive data found by a detector.
/// </summary>
/// <param name="Kind">Finding kind (e.g. <c>pan</c>), mapped to data classes by the compliance profiles.</param>
/// <param name="Start">Start offset.</param>
/// <param name="Length">Length.</param>
public sealed record DetectedSpan(string Kind, int Start, int Length);

/// <summary>
/// A detector pack: fast pattern matching with validation, never NLP. Packs are named for the data
/// they find, not for any regulation; profiles decide which packs run and what their findings mean.
/// </summary>
public interface ISensitiveDataDetector
{
    /// <summary>Pack id referenced by compliance profiles.</summary>
    string Pack { get; }

    /// <summary>
    /// Finds sensitive spans.
    /// </summary>
    /// <param name="text">Text to scan.</param>
    /// <returns>Spans found, in the offsets of <paramref name="text"/>.</returns>
    IEnumerable<DetectedSpan> Detect(string text);
}

/// <summary>
/// One rule of a pattern-based pack: a regex (whose <c>value</c> group, if present, is the reported span) and an optional
/// validator for the matched value.
/// </summary>
/// <param name="Kind">Finding kind.</param>
/// <param name="Pattern">Pattern.</param>
/// <param name="Validate">Validator over the span text; <c>null</c> accepts every match.</param>
public sealed record PatternRule(string Kind, Regex Pattern, Func<Match, string, bool>? Validate = null);

/// <summary>
/// Base for packs defined as pattern rules. Rules match the <see cref="NormalizedText"/> form of the text, so full-width
/// digits and zero-width characters do not hide a match, and spans are reported in the original text. A regex timeout
/// yields a <c>scan-timeout</c> finding, which no profile maps, so pathological input is treated as a violation (fail
/// closed) rather than as clean.
/// </summary>
public abstract class PatternDetector : ISensitiveDataDetector
{
    /// <summary>
    /// Timeout per regex evaluation. It bounds catastrophic backtracking, not ordinary latency: the patterns run in
    /// microseconds, so the margin absorbs CPU starvation (a busy node) without turning clean results into
    /// <c>scan-timeout</c> blocks.
    /// </summary>
    public static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    /// <summary>Finding kind reported when a pattern times out.</summary>
    public const string TimeoutKind = "scan-timeout";

    /// <inheritdoc />
    public abstract string Pack { get; }

    /// <summary>The pack's rules.</summary>
    protected abstract IReadOnlyList<PatternRule> Rules { get; }

    /// <inheritdoc />
    public IEnumerable<DetectedSpan> Detect(string text)
    {
        var normalized = NormalizedText.Of(text);
        var spans = new List<DetectedSpan>();
        foreach (var rule in Rules)
        {
            try
            {
                foreach (Match match in rule.Pattern.Matches(normalized.Text))
                {
                    var group = match.Groups["value"] is { Success: true } value ? value : (Group)match;
                    if (rule.Validate is not null && !rule.Validate(match, group.Value)) continue;
                    var (start, length) = normalized.Original(group.Index, group.Length);
                    spans.Add(new DetectedSpan(rule.Kind, start, length));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                spans.Add(new DetectedSpan(TimeoutKind, 0, text.Length));
            }
        }

        return spans;
    }

    /// <summary>
    /// Compiles a pattern with the standard options and timeout.
    /// </summary>
    /// <param name="pattern">Pattern.</param>
    /// <param name="ignoreCase">Whether matching ignores case.</param>
    /// <returns>The regex.</returns>
    protected static Regex Compile(string pattern, bool ignoreCase = false) =>
        new(pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None), MatchTimeout);

    /// <summary>
    /// Returns the digits of a value (separators removed).
    /// </summary>
    /// <param name="value">Value.</param>
    /// <returns>Digits only.</returns>
    protected static string Digits(string value) => string.Concat(value.Where(char.IsAsciiDigit));
}
