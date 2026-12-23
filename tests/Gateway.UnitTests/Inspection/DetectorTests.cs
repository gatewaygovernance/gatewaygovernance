using System.Text.Json;
using Gateway.Inspection;
using Platform.Guardrail.Detectors;
using Microsoft.Extensions.Options;

namespace Gateway.UnitTests.Inspection;

/// <summary>
/// Detector packs (plan item 4.3): check-digit validators, and per-pack precision and recall measured on the labeled
/// corpus in <c>detector-corpus.json</c>.
/// </summary>
public sealed class DetectorTests
{
    /// <summary>Minimum precision and recall on the corpus; raise as the corpus grows.</summary>
    private const double Target = 0.95;

    private static readonly DetectorCatalog Catalog = new InspectionOptions().DetectorCatalog();

    /// <summary>Check digits accept published test values and reject one-digit changes.</summary>
    [Fact]
    public void Checksums_AcceptValidAndRejectAltered()
    {
        Assert.True(Checksums.Luhn("4111111111111111"));
        Assert.False(Checksums.Luhn("4111111111111112"));
        Assert.True(Checksums.AbaRouting("021000021"));
        Assert.False(Checksums.AbaRouting("021000022"));
        Assert.True(Checksums.Iban("GB82WEST12345698765432"));
        Assert.False(Checksums.Iban("GB82WEST12345698765433"));
        Assert.True(Checksums.Ssn("123", "45", "6789"));
        Assert.False(Checksums.Ssn("900", "45", "6789"));
        Assert.True(Checksums.Itin("912701234"));
        Assert.False(Checksums.Itin("912661234"));
        Assert.False(Checksums.Itin("812701234"));
        Assert.True(Checksums.Ein("123456789"));
        Assert.False(Checksums.Ein("071234567"));
        Assert.False(Checksums.Ein("120000000"));
    }

    /// <summary>Each pack meets the precision and recall target on the labeled corpus.</summary>
    /// <param name="pack">Pack id.</param>
    [Theory]
    [InlineData("payment-card")]
    [InlineData("financial-account")]
    [InlineData("health-record")]
    [InlineData("common-pii")]
    [InlineData("government-id")]
    public void Packs_MeetPrecisionAndRecallOnCorpus(string pack)
    {
        var detector = Catalog.Find(pack)!;
        int truePositives = 0, falsePositives = 0, falseNegatives = 0;
        var misses = new List<string>();
        foreach (var sample in Corpus().Where(s => s.Pack == pack))
        {
            var found = detector.Detect(sample.Text).Select(s => s.Kind).ToList();
            var expected = sample.Kinds.ToList();
            foreach (var kind in found.ToList())
            {
                if (expected.Remove(kind)) truePositives++;
                else
                {
                    falsePositives++;
                    misses.Add($"FP {kind}: {sample.Text}");
                }
            }

            falseNegatives += expected.Count;
            misses.AddRange(expected.Select(k => $"FN {k}: {sample.Text}"));
        }

        var precision = truePositives / (double)Math.Max(1, truePositives + falsePositives);
        var recall = truePositives / (double)Math.Max(1, truePositives + falseNegatives);
        Assert.True(precision >= Target && recall >= Target, $"{pack}: precision {precision:P0}, recall {recall:P0}\n{string.Join('\n', misses)}");
    }

    /// <summary>Configured packs run alongside built-ins; a duplicate pack id is a startup error.</summary>
    [Fact]
    public void CustomPacks_AreLoadedAndUnique()
    {
        var catalog = new InspectionOptions
        {
            CustomPacks = [new CustomPackOptions { Id = "employee-id", Patterns = new() { ["employee-id"] = @"\bEMP-(?<value>\d{6})\b" } }],
        }.DetectorCatalog();

        var span = Assert.Single(catalog.Find("employee-id")!.Detect("Owner EMP-123456"));

        Assert.Equal(("employee-id", 10, 6), (span.Kind, span.Start, span.Length));
        Assert.Throws<InvalidOperationException>(() => new InspectionOptions
        {
            CustomPacks = [new CustomPackOptions { Id = "common-pii" }],
        }.DetectorCatalog());
    }

    /// <summary>
    /// Loads the labeled corpus.
    /// </summary>
    private static IEnumerable<Sample> Corpus()
    {
        using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Inspection", "detector-corpus.json"));
        return JsonDocument.Parse(stream).RootElement.GetProperty("samples").EnumerateArray()
            .Select(s => new Sample(
                s.GetProperty("pack").GetString()!,
                s.GetProperty("text").GetString()!,
                s.GetProperty("kinds").EnumerateArray().Select(k => k.GetString()!).ToList()))
            .ToList();
    }

    /// <summary>
    /// One labeled sample.
    /// </summary>
    /// <param name="Pack">Pack.</param>
    /// <param name="Text">Text.</param>
    /// <param name="Kinds">Expected finding kinds.</param>
    private sealed record Sample(string Pack, string Text, IReadOnlyList<string> Kinds);
}
