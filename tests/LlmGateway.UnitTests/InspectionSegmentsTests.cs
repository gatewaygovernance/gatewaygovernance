using LlmGateway.Pipeline.Inspection;
using Platform.Guardrail.Contract;

namespace LlmGateway.UnitTests;

/// <summary>
/// How text is gathered for inspection: JSON decoded value by value after its property name, names that cannot be
/// rewritten, and JSON that cannot be inspected as such.
/// </summary>
public sealed class InspectionSegmentsTests
{
    /// <summary>Escapes are decoded and each value is inspected after its property name; numbers are inspected too.</summary>
    [Fact]
    public void Json_IsInspectedDecodedValueByValue()
    {
        var segments = new InspectionSegments();

        segments.AddJson("{\"\\u004dRN\":\"A1234567\",\"nested\":{\"card\":\"\\u0034111\"},\"ids\":[42]}", _ => { });

        Assert.Equal(["MRN: A1234567", "nested", "card: 4111", "ids", "42"], segments.Segments.Select(s => s.Text));
        Assert.All(segments.Segments, s => Assert.False(s.Uninspectable));
    }

    /// <summary>A finding in a property name or a name without a writer cannot be redacted; one in a value can.</summary>
    [Fact]
    public void NamesCannotBeRedacted()
    {
        var segments = new InspectionSegments();
        segments.AddJson("{\"4111111111111111\":\"x\",\"card\":\"4111111111111111\"}", _ => { });
        segments.Add("lookup", null);

        Assert.True(segments.CannotRedact(Finding(0, 0)));
        Assert.False(segments.CannotRedact(Finding(1, "card: ".Length)));
        Assert.True(segments.CannotRedact(Finding(2, 0)));
    }

    /// <summary>Invalid JSON, and JSON that repeats a property name, is inspected as text and marked as not inspectable.</summary>
    /// <param name="json">Arguments.</param>
    [Theory]
    [InlineData("{\"card\": \"4111")]
    [InlineData("{\"card\":\"x\",\"card\":\"4111111111111111\"}")]
    public void UnreadableJson_IsUninspectable(string json)
    {
        var segments = new InspectionSegments();

        segments.AddJson(json, _ => { });

        var segment = Assert.Single(segments.Segments);
        Assert.Equal((json, true), (segment.Text, segment.Uninspectable));
        Assert.True(segments.CannotRedact(Finding(0, 0)));
    }

    /// <summary>
    /// A finding at an offset of a segment.
    /// </summary>
    private static GuardrailFindingV1 Finding(int segment, int start) => new("payment-card", "pan", segment, start, 16, "redact");
}
