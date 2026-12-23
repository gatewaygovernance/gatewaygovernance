using System.Buffers;
using System.Globalization;
using System.Text;

namespace Platform.Guardrail.Detectors;

/// <summary>
/// Text as the detectors see it: compatibility-normalized (NFKC, so full-width and other compatibility digits and letters
/// become their plain forms) with format characters (Unicode category Cf: zero-width spaces and joiners, soft hyphens,
/// bidirectional controls) removed, so neither can be slipped into a number or a label to defeat a pattern. Each
/// normalized character remembers the range of the original text it came from, so a span found in the normalized text
/// maps back to the original, where it is reported and redacted.
/// </summary>
public sealed class NormalizedText
{
    private readonly int[]? _starts;
    private readonly int[]? _ends;
    private readonly int _originalLength;

    /// <summary>
    /// Creates the normalized form.
    /// </summary>
    /// <param name="text">Normalized text.</param>
    /// <param name="starts">Original start of each normalized character; <c>null</c> when the text was already normal.</param>
    /// <param name="ends">Original end (exclusive) of each normalized character.</param>
    /// <param name="originalLength">Length of the original text.</param>
    private NormalizedText(string text, int[]? starts, int[]? ends, int originalLength)
    {
        Text = text;
        _starts = starts;
        _ends = ends;
        _originalLength = originalLength;
    }

    /// <summary>The normalized text.</summary>
    public string Text { get; }

    /// <summary>
    /// Normalizes text. ASCII text is already normal and is used as is. A code point is normalized together with the
    /// combining marks that follow it; unpaired surrogates are kept unchanged.
    /// </summary>
    /// <param name="text">Original text.</param>
    /// <returns>The normalized text.</returns>
    public static NormalizedText Of(string text)
    {
        if (Ascii.IsValid(text)) return new NormalizedText(text, null, null, text.Length);

        var builder = new StringBuilder(text.Length);
        var starts = new List<int>(text.Length);
        var ends = new List<int>(text.Length);
        var position = 0;
        while (position < text.Length)
        {
            var start = position;
            if (Rune.DecodeFromUtf16(text.AsSpan(position), out var rune, out var consumed) != OperationStatus.Done)
            {
                Append(builder, starts, ends, text.AsSpan(start, consumed), start, start + consumed);
                position += consumed;
                continue;
            }

            position += consumed;
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format) continue;
            while (position < text.Length && Rune.DecodeFromUtf16(text.AsSpan(position), out var next, out var length) == OperationStatus.Done && IsCombining(next))
            {
                position += length;
            }

            var cluster = text[start..position];
            Append(builder, starts, ends, cluster.IsNormalized(NormalizationForm.FormKC) ? cluster : cluster.Normalize(NormalizationForm.FormKC), start, position);
        }

        return new NormalizedText(builder.ToString(), [.. starts], [.. ends], text.Length);
    }

    /// <summary>
    /// Maps a span of the normalized text back to the original text: from the start of its first character's source to
    /// the end of its last one's, so characters removed inside the span are covered too.
    /// </summary>
    /// <param name="start">Start in the normalized text.</param>
    /// <param name="length">Length in the normalized text.</param>
    /// <returns>The span in the original text.</returns>
    public (int Start, int Length) Original(int start, int length)
    {
        if (_starts is null || _ends is null) return (start, length);
        var from = start < _starts.Length ? _starts[start] : _originalLength;
        if (length <= 0) return (from, 0);
        var to = _ends[Math.Min(start + length, _ends.Length) - 1];
        return (from, to - from);
    }

    /// <summary>
    /// Appends normalized characters, except format characters, each mapped to its source range.
    /// </summary>
    private static void Append(StringBuilder builder, List<int> starts, List<int> ends, ReadOnlySpan<char> normalized, int start, int end)
    {
        for (var i = 0; i < normalized.Length; i++)
        {
            if (char.GetUnicodeCategory(normalized[i]) == UnicodeCategory.Format) continue;
            builder.Append(normalized[i]);
            starts.Add(start);
            ends.Add(end);
        }
    }

    /// <summary>
    /// Returns whether a code point is a combining mark, normalized with the code point before it.
    /// </summary>
    private static bool IsCombining(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
}
