using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Platform.Guardrail.Detectors;

namespace Platform.Guardrail;

/// <summary>
/// Optional named-entity recognition for names, addresses and other free-text identifiers (GR-F01, ADR-0015
/// decision 2). Pattern packs stay deterministic; recognition is an opt-in addition.
/// </summary>
public interface IEntityRecognizer
{
    /// <summary>
    /// Finds entities in text.
    /// </summary>
    /// <param name="text">Text.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Entity spans; the kind is the recognizer's entity type in lower kebab case.</returns>
    Task<IReadOnlyList<DetectedSpan>> RecognizeAsync(string text, CancellationToken cancellationToken);
}

/// <summary>
/// The default: no recognition, no dependency.
/// </summary>
public sealed class NoEntityRecognizer : IEntityRecognizer
{
    /// <inheritdoc />
    public Task<IReadOnlyList<DetectedSpan>> RecognizeAsync(string text, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<DetectedSpan>>([]);
}

/// <summary>
/// Adapter for a Microsoft Presidio analyzer (<c>POST {endpoint}/analyze</c>), off unless an endpoint is configured.
/// Entities below <paramref name="minimumScore"/> are ignored. A failure throws, so the caller treats recognition as
/// unavailable in its configured mode (fail closed in block mode).
/// </summary>
/// <param name="http">HTTP client whose base address is the analyzer.</param>
/// <param name="minimumScore">Lowest confidence accepted (0-1).</param>
public sealed class PresidioEntityRecognizer(HttpClient http, double minimumScore = 0.6) : IEntityRecognizer
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<DetectedSpan>> RecognizeAsync(string text, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync("analyze", new AnalyzeRequest(text, "en"), cancellationToken);
        response.EnsureSuccessStatusCode();
        var entities = await response.Content.ReadFromJsonAsync<List<AnalyzeResult>>(cancellationToken) ?? [];
        return entities.Where(e => e.Score >= minimumScore && e.End > e.Start)
            .Select(e => new DetectedSpan(e.EntityType.ToLowerInvariant().Replace('_', '-'), e.Start, e.End - e.Start))
            .ToList();
    }

    /// <summary>Analyzer request.</summary>
    /// <param name="Text">Text.</param>
    /// <param name="Language">Language.</param>
    private sealed record AnalyzeRequest([property: JsonPropertyName("text")] string Text, [property: JsonPropertyName("language")] string Language);

    /// <summary>Analyzer result.</summary>
    /// <param name="EntityType">Entity type, e.g. <c>PERSON</c>.</param>
    /// <param name="Start">Start offset.</param>
    /// <param name="End">End offset.</param>
    /// <param name="Score">Confidence.</param>
    private sealed record AnalyzeResult(
        [property: JsonPropertyName("entity_type")] string EntityType,
        [property: JsonPropertyName("start")] int Start,
        [property: JsonPropertyName("end")] int End,
        [property: JsonPropertyName("score")] double Score);
}
