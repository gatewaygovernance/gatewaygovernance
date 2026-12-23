using Platform.Guardrail;
using Platform.Guardrail.Contract;
using Platform.Guardrail.Detectors;

namespace Platform.UnitTests.Guardrail;

/// <summary>
/// Detectors see compatibility-normalized text without format characters, so zero-width characters and full-width
/// digits cannot hide sensitive data, and findings still point at the original text.
/// </summary>
public sealed class NormalizationTests
{
    /// <summary>Zero-width and format characters inside a number, and full-width digits, are still found, over the original span.</summary>
    [Theory]
    [InlineData("Card 4111​1111​1111​1111 on file.")]
    [InlineData("Card 4111­1111⁠ 1111﻿ 1111 on file.")]
    [InlineData("Card ４１１１ １１１１ １１１１ １１１１ on file.")]
    public void HiddenCardNumbers_AreFound(string text)
    {
        var span = Assert.Single(new PaymentCardDetector().Detect(text));

        Assert.Equal(("pan", "Card ".Length), (span.Kind, span.Start));
        Assert.Equal(" on file.", text[(span.Start + span.Length)..]);
    }

    /// <summary>A label broken by a zero-width character still labels its value, and the value maps back to the original.</summary>
    [Fact]
    public void BrokenLabels_StillLabel()
    {
        const string text = "Mem​ber‌ ID: XJ‍1234567.";

        var span = Assert.Single(new HealthRecordDetector().Detect(text));

        Assert.Equal(("member-id", "XJ‍1234567"), (span.Kind, text.Substring(span.Start, span.Length)));
    }

    /// <summary>The engine reports normalized findings in the segment's original offsets, so redaction removes the whole value.</summary>
    [Fact]
    public async Task EngineFindings_UseOriginalOffsets()
    {
        const string text = "​​SSN １２３-４５-６７８９ ok";
        var engine = new GuardrailEngine(new DetectorCatalog([]), new NoEntityRecognizer(), new GuardrailSettings(["common-pii"], new Dictionary<string, string>()));

        var verdict = await engine.InspectAsync(new GuardrailRequestV1("t", [new GuardrailSegmentV1(0, text)], new GuardrailContextV1("a", "p")), CancellationToken.None);

        var finding = Assert.Single(verdict.Findings);
        Assert.Equal("ssn", finding.Kind);
        Assert.Equal("SSN [x] ok", text[2..finding.Start] + "[x]" + text[(finding.Start + finding.Length)..]);
    }

    /// <summary>ASCII text is used as is, and unpaired surrogates do not break normalization.</summary>
    [Fact]
    public void AsciiAndBrokenText_AreSafe()
    {
        Assert.Equal("plain 123", NormalizedText.Of("plain 123").Text);
        Assert.Equal((3, 2), NormalizedText.Of("plain 123").Original(3, 2));
        Assert.Equal("a\uD800b1", NormalizedText.Of("a\uD800b１").Text);
    }
}
