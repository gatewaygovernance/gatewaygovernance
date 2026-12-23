using Platform.Guardrail.Contract;
using Platform.Guardrail.Detectors;
using Platform.Guardrail.Safety;
using Platform.Security.Injection;

namespace Platform.Guardrail;

/// <summary>
/// Settings for a guardrail engine.
/// </summary>
/// <param name="DefaultPacks">Packs run when a request names none.</param>
/// <param name="Actions">Action per finding kind; unlisted kinds get <paramref name="DefaultAction"/>.</param>
/// <param name="DefaultAction">Action for kinds not in <paramref name="Actions"/>; <c>block</c> unless configured otherwise.</param>
/// <param name="InjectionThreshold">Prompt-injection score threshold.</param>
public sealed record GuardrailSettings(
    IReadOnlyList<string> DefaultPacks,
    IReadOnlyDictionary<string, string> Actions,
    string DefaultAction = "block",
    int InjectionThreshold = PromptInjectionScanner.DefaultThreshold);

/// <summary>
/// Runs a v1 guardrail request (ADR-0015 decision 1): the requested detector packs, the prompt-injection scanner,
/// optional entity recognition and the requested content-safety categories, over every segment. The detectors, the
/// scanner and the classifier see the <see cref="NormalizedText"/> form of a segment; findings are reported in the
/// segment's original offsets. The same engine serves
/// the standalone service and in-process callers, so every component inspects with the same code at the same version.
/// </summary>
/// <param name="catalog">Detector packs.</param>
/// <param name="recognizer">Entity recognizer.</param>
/// <param name="settings">Defaults and actions.</param>
/// <param name="safety">Content-safety classifier; the built-in rules when not given.</param>
public sealed class GuardrailEngine(DetectorCatalog catalog, IEntityRecognizer recognizer, GuardrailSettings settings, IContentSafetyClassifier? safety = null)
{
    /// <summary>Source name for prompt-injection findings.</summary>
    public const string InjectionSource = "prompt-injection";

    /// <summary>Source name for entity-recognition findings.</summary>
    public const string EntitySource = "entity-recognition";

    private readonly PromptInjectionScanner _scanner = new();

    private readonly IContentSafetyClassifier _safety = safety ?? new RuleSafetyClassifier();

    /// <summary>Content-safety categories this engine can score.</summary>
    public IReadOnlyCollection<string> SafetyCategories => _safety.Categories;

    /// <summary>
    /// Inspects the request.
    /// </summary>
    /// <param name="request">Request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The verdict.</returns>
    public async Task<GuardrailVerdictV1> InspectAsync(GuardrailRequestV1 request, CancellationToken cancellationToken)
    {
        var packs = request.Packs ?? settings.DefaultPacks;
        var unknown = packs.Where(p => catalog.Find(p) is null).Distinct(StringComparer.Ordinal).ToList();
        var detectors = packs.Select(catalog.Find).OfType<ISensitiveDataDetector>().ToList();
        var categories = (request.SafetyCategories ?? []).Distinct(StringComparer.Ordinal).ToList();
        var unknownCategories = categories.Where(c => !_safety.Categories.Contains(c)).ToList();
        var scored = categories.Except(unknownCategories).ToList();
        var findings = new List<GuardrailFindingV1>();

        foreach (var segment in request.Segments)
        {
            foreach (var detector in detectors)
            {
                findings.AddRange(detector.Detect(segment.Text).Select(s => Finding(detector.Pack, s.Kind, segment.Index, (s.Start, s.Length))));
            }

            var normalized = NormalizedText.Of(segment.Text);
            if (request.ScanInjection ?? true)
            {
                var scan = _scanner.Scan(normalized.Text, settings.InjectionThreshold);
                if (scan.IsSuspicious) findings.AddRange(scan.Findings.Select(f => Finding(InjectionSource, f.RuleId, segment.Index, normalized.Original(f.Index, f.Length))));
            }

            var entities = await recognizer.RecognizeAsync(segment.Text, cancellationToken);
            findings.AddRange(entities.Select(e => Finding(EntitySource, e.Kind, segment.Index, (e.Start, e.Length))));

            if (scored.Count > 0)
            {
                var signals = await _safety.ClassifyAsync(normalized.Text, scored, cancellationToken);
                findings.AddRange(signals.Select(s => Finding(ContentSafety.Source, s.Category, segment.Index, normalized.Original(s.Start, s.Length)) with { Score = s.Score }));
            }
        }

        return new GuardrailVerdictV1(findings, unknown, unknownCategories);
    }

    /// <summary>
    /// Builds a finding, at a span of the segment's original text, with its configured action.
    /// </summary>
    private GuardrailFindingV1 Finding(string source, string kind, int segment, (int Start, int Length) span) =>
        new(source, kind, segment, span.Start, span.Length, settings.Actions.GetValueOrDefault(kind, settings.DefaultAction));
}
