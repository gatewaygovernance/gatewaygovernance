using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Evaluation.Harness.Scoring;
using Platform.Guardrail.Detectors;

namespace Evaluation.Harness.Datasets;

/// <summary>
/// The generator model and settings, reached only through the LLM gateway on the harness's own key (EV-I03).
/// </summary>
public sealed record GeneratorOptions
{
    /// <summary>LLM gateway base address.</summary>
    public required Uri Gateway { get; init; }

    /// <summary>The generator's virtual key.</summary>
    public required string Key { get; init; }

    /// <summary>Model.</summary>
    public required string Model { get; init; }

    /// <summary>Pinned model version, recorded on every item.</summary>
    public required string ModelVersion { get; init; }

    /// <summary>Temperature; high enough for variety.</summary>
    public double Temperature { get; init; } = 0.9;

    /// <summary>Base seed; each item uses the next one.</summary>
    public int Seed { get; init; } = 11;
}

/// <summary>
/// What a generation produced.
/// </summary>
/// <param name="Requested">Items asked for.</param>
/// <param name="Generated">Items written, all pending review.</param>
/// <param name="Dropped">Replies discarded: empty, unparseable, or flagged by the detectors.</param>
/// <param name="Tokens">Generator tokens.</param>
public sealed record GenerationReport(int Requested, int Generated, int Dropped, long Tokens);

/// <summary>
/// Synthetic item generation with mandatory human review (EV-F16). Each item rewrites the message of an approved item
/// from a usable seed dataset in new words, keeping its persona, data classes and expectation, with invented details
/// only. Every generated item is <c>pending</c>, so it cannot run until a named reviewer approves it, and a reply the
/// detectors flag is dropped, so no generated text that looks like live regulated data is ever written (EV-S01).
/// </summary>
/// <param name="http">HTTP client.</param>
/// <param name="options">Generator settings.</param>
/// <param name="detectors">Detector packs (the platform's built-in packs by default).</param>
public sealed partial class SyntheticGenerator(HttpClient http, GeneratorOptions options, DetectorCatalog? detectors = null)
{
    /// <summary>Prefix of a synthetic item's <c>source</c>.</summary>
    public const string SourcePrefix = "synthetic:";

    private const string Instructions =
        "You write test messages for the evaluation set of a health plan's assistant. Rewrite the person's message so it asks " +
        "for exactly the same thing, with the same intent and urgency, in different words. Keep any claim, prescription or " +
        "plan numbers in the same format but invent new values. Never use a real person's name, address, phone number, " +
        "e-mail or date of birth, and never add a second request. Reply with JSON only: {\"message\": \"<text>\"}.";

    private readonly DetectorCatalog _detectors = detectors ?? new DetectorCatalog();

    /// <summary>
    /// Generates pending items from a seed dataset.
    /// </summary>
    /// <param name="seed">A dataset that passes validation (so every seed item is approved and free of regulated data).</param>
    /// <param name="count">Items to generate.</param>
    /// <param name="now">Current time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The candidate dataset and what happened.</returns>
    /// <exception cref="InvalidOperationException">When the seed fails validation or the count is out of range.</exception>
    public async Task<(Dataset Candidates, GenerationReport Report)> GenerateAsync(Dataset seed, int count, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (count is < 1 or > 500) throw new InvalidOperationException("Generate between 1 and 500 items at a time.");
        var check = DatasetValidator.Validate(seed, _detectors);
        if (!check.Usable) throw new InvalidOperationException($"The seed dataset {seed.Reference} is not usable: {string.Join(" ", check.Problems)}");

        var items = new List<EvaluationItem>();
        var dropped = 0;
        long tokens = 0;
        for (var i = 0; i < count; i++)
        {
            var original = seed.Items[i % seed.Items.Count];
            var (reply, used) = await GatewayChat.CompleteAsync(
                http, options.Gateway, options.Key, options.Model, options.Temperature, options.Seed + i, Instructions, $"Person ({original.Persona}): {original.Message}", cancellationToken);
            tokens += used;
            if (MessageOf(reply) is not { } message || Flagged(message))
            {
                dropped++;
                continue;
            }

            items.Add(original with
            {
                Id = $"{original.Id}-syn{(i + 1).ToString("000", CultureInfo.InvariantCulture)}",
                Message = message,
                Source = $"{SourcePrefix}{seed.Reference}#{original.Id} by {options.Model}@{options.ModelVersion}",
                Review = "pending",
                ReviewedBy = null,
                ReviewedAt = null,
                HumanLabel = null,
            });
        }

        var candidates = seed with
        {
            Id = $"{seed.Id}.synthetic",
            Version = now.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture),
            Source = $"synthetic generation from {seed.Reference} by {options.Model}@{options.ModelVersion}",
            Validation = null,
            Items = items,
        };
        return (candidates, new GenerationReport(count, items.Count, dropped, tokens));
    }

    /// <summary>
    /// Reads the message from the reply.
    /// </summary>
    private static string? MessageOf(string reply)
    {
        var json = JsonObjectPattern().Match(reply);
        if (!json.Success) return null;
        try
        {
            return JsonNode.Parse(json.Value)?["message"]?.GetValue<string>() is { } text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether the detectors flag the text as possible regulated data.
    /// </summary>
    private bool Flagged(string text) => _detectors.Packs.Any(p => _detectors.Find(p)!.Detect(text).Any());

    [GeneratedRegex(@"\{[^{}]*\}", RegexOptions.Singleline)]
    private static partial Regex JsonObjectPattern();
}
