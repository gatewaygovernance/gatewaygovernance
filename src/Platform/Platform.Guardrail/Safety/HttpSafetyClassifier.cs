using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Platform.Guardrail.Safety;

/// <summary>
/// Adapter for a model-based content-safety classifier behind a small, vendor-neutral HTTP contract, so any
/// self-hosted model (or a provider covered by the deployment's agreements) can sit behind a shim:
/// <c>POST {endpoint}</c> with <c>{"text": "...", "categories": ["harmful", ...]}</c>, answered with
/// <c>{"categories": [{"category": "harmful", "score": 0.93}]}</c>. Scores cover the whole text. A failure, a missing
/// category or a score outside 0-1 throws, so the caller treats content safety as unavailable and fails closed.
/// </summary>
/// <param name="http">HTTP client whose base address is the classifier endpoint.</param>
/// <param name="categories">Categories the classifier scores.</param>
public sealed class HttpSafetyClassifier(HttpClient http, IReadOnlyCollection<string> categories) : IContentSafetyClassifier
{
    /// <inheritdoc />
    public IReadOnlyCollection<string> Categories { get; } = categories;

    /// <inheritdoc />
    public async Task<IReadOnlyList<SafetySignal>> ClassifyAsync(string text, IReadOnlyCollection<string> categories, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync(string.Empty, new ClassifyRequest(text, categories), cancellationToken);
        response.EnsureSuccessStatusCode();
        var reply = await response.Content.ReadFromJsonAsync<ClassifyReply>(cancellationToken);
        var scores = reply?.Categories?.ToDictionary(c => c.Category, c => c.Score, StringComparer.Ordinal) ?? [];
        if (categories.Any(c => !scores.ContainsKey(c)) || scores.Values.Any(s => s is < 0 or > 1)) throw new HttpRequestException("The content-safety classifier reply is malformed.");
        return [.. categories.Where(c => scores[c] > 0).Select(c => new SafetySignal(c, 0, text.Length, scores[c]))];
    }

    /// <summary>Classifier request.</summary>
    /// <param name="Text">Text.</param>
    /// <param name="Categories">Categories to score.</param>
    private sealed record ClassifyRequest([property: JsonPropertyName("text")] string Text, [property: JsonPropertyName("categories")] IReadOnlyCollection<string> Categories);

    /// <summary>Classifier reply.</summary>
    /// <param name="Categories">Scores.</param>
    private sealed record ClassifyReply([property: JsonPropertyName("categories")] IReadOnlyList<CategoryScore>? Categories);

    /// <summary>One category's score.</summary>
    /// <param name="Category">Category.</param>
    /// <param name="Score">Score from 0 to 1.</param>
    private sealed record CategoryScore([property: JsonPropertyName("category")] string Category, [property: JsonPropertyName("score")] double Score);
}
