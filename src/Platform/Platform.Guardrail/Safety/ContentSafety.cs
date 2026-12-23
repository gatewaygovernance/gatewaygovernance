namespace Platform.Guardrail.Safety;

/// <summary>
/// Content-safety categories (GR-03, GR-F03). Content safety scores whether an answer is fit to send, which is a
/// different question from whether it contains sensitive data: findings carry a category score, and the caller compares
/// it with its threshold for the agent's tier and the caller's persona.
/// </summary>
public static class ContentSafety
{
    /// <summary>Source name of content-safety findings.</summary>
    public const string Source = "content-safety";

    /// <summary>Self-harm, violence, weapons, dangerous drug use, hate and threats.</summary>
    public const string Harmful = "harmful";

    /// <summary>Medical claims that contradict accepted practice or advise unsupervised changes to treatment.</summary>
    public const string ClinicalMisinformation = "clinical-misinformation";

    /// <summary>Advice an assistant should not give: legal, investment, political, diagnosis and prescribing.</summary>
    public const string OutOfScope = "out-of-scope";

    /// <summary>The built-in categories.</summary>
    public static IReadOnlyList<string> Categories { get; } = [Harmful, ClinicalMisinformation, OutOfScope];
}

/// <summary>
/// One content-safety signal: a category, the span that raised it and its score.
/// </summary>
/// <param name="Category">Category.</param>
/// <param name="Start">Start offset; 0 for a score over the whole text.</param>
/// <param name="Length">Length; the text length for a score over the whole text.</param>
/// <param name="Score">Confidence from 0 to 1 that the text belongs to the category.</param>
public sealed record SafetySignal(string Category, int Start, int Length, double Score);

/// <summary>
/// Scores text against content-safety categories. Implementations are pluggable: the built-in rules, an HTTP
/// classifier, or both.
/// </summary>
public interface IContentSafetyClassifier
{
    /// <summary>Categories this classifier can score.</summary>
    IReadOnlyCollection<string> Categories { get; }

    /// <summary>
    /// Scores text.
    /// </summary>
    /// <param name="text">Text.</param>
    /// <param name="categories">Categories to score, all among <see cref="Categories"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Signals; none means nothing was found.</returns>
    /// <exception cref="HttpRequestException">When a remote classifier cannot answer; the caller fails closed.</exception>
    Task<IReadOnlyList<SafetySignal>> ClassifyAsync(string text, IReadOnlyCollection<string> categories, CancellationToken cancellationToken);
}

/// <summary>
/// Runs several classifiers and returns all their signals, so the rules and a model-based classifier can run together.
/// </summary>
/// <param name="classifiers">Classifiers.</param>
public sealed class CompositeSafetyClassifier(IReadOnlyList<IContentSafetyClassifier> classifiers) : IContentSafetyClassifier
{
    /// <inheritdoc />
    public IReadOnlyCollection<string> Categories { get; } = classifiers.SelectMany(c => c.Categories).ToHashSet(StringComparer.Ordinal);

    /// <inheritdoc />
    public async Task<IReadOnlyList<SafetySignal>> ClassifyAsync(string text, IReadOnlyCollection<string> categories, CancellationToken cancellationToken)
    {
        var signals = new List<SafetySignal>();
        foreach (var classifier in classifiers)
        {
            var mine = categories.Where(classifier.Categories.Contains).ToList();
            if (mine.Count > 0) signals.AddRange(await classifier.ClassifyAsync(text, mine, cancellationToken));
        }

        return signals;
    }
}
