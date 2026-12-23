using System.Text;
using Platform.Guardrail.Detectors;

namespace Platform.Observability.Logging;

/// <summary>
/// Masks sensitive data in application log text (LG-05, OB-I03, CP-02) with every built-in detector pack: card and
/// account numbers, health identifiers, government ids, email addresses and phone numbers. Logs are written to be
/// content-free; this is the backstop for a value that reaches a message anyway, such as through an exception from a
/// dependency, so it never reaches the logging platform.
/// </summary>
/// <param name="catalog">Detector packs.</param>
public sealed class LogRedactor(DetectorCatalog catalog)
{
    /// <summary>A redactor with the built-in packs.</summary>
    public static LogRedactor Default { get; } = new(new DetectorCatalog());

    /// <summary>
    /// Returns the text with each finding replaced by <c>[REDACTED:kind]</c>.
    /// </summary>
    /// <param name="text">Text, if any.</param>
    /// <returns>The masked text; the same instance when nothing was found.</returns>
    public string? Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        var spans = catalog.Packs.SelectMany(p => catalog.Find(p)!.Detect(text)).OrderBy(s => s.Start).ThenByDescending(s => s.Length).ToList();
        if (spans.Count == 0) return text;

        var result = new StringBuilder(text.Length);
        var position = 0;
        foreach (var span in spans)
        {
            if (span.Start < position) continue;
            result.Append(text, position, span.Start - position).Append("[REDACTED:").Append(span.Kind).Append(']');
            position = span.Start + span.Length;
        }

        return result.Append(text, position, text.Length - position).ToString();
    }

    /// <summary>
    /// Returns an exception's text, masked: type, message and stack trace, with inner exceptions.
    /// </summary>
    /// <param name="exception">Exception.</param>
    /// <returns>The masked text.</returns>
    public string RedactException(Exception exception) => Redact(exception.ToString())!;
}
