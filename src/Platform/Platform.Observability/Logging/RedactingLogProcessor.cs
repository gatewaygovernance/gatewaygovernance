using System.Collections;
using System.Globalization;
using OpenTelemetry;
using OpenTelemetry.Logs;

namespace Platform.Observability.Logging;

/// <summary>
/// Masks sensitive data in every log record before the OTLP exporter sees it: the formatted message, the body, every
/// attribute and the exception. An attribute that is not a string is masked through its text (a number can be a card
/// number, an object's <c>ToString()</c> can carry anything): it keeps its type when nothing is found, and becomes the
/// masked text otherwise. Registered ahead of the exporter, so nothing unmasked leaves the process. Scopes cannot be
/// rewritten here, so <see cref="ObservabilityExtensions.AddPlatformObservability"/> does not export them.
/// </summary>
/// <param name="redactor">Redactor.</param>
public sealed class RedactingLogProcessor(LogRedactor redactor) : BaseProcessor<LogRecord>
{
    /// <inheritdoc />
    public override void OnEnd(LogRecord data)
    {
        data.FormattedMessage = redactor.Redact(data.FormattedMessage);
        data.Body = redactor.Redact(data.Body);
        if (data.Attributes is { } attributes)
        {
            data.Attributes = attributes.Select(a => new KeyValuePair<string, object?>(a.Key, Redact(a.Value))).ToList();
        }

        if (data.Exception is { } exception) data.Exception = new RedactedException(exception, redactor);
    }

    /// <summary>
    /// Masks one attribute value through its text, keeping the original value when nothing was found.
    /// </summary>
    private object? Redact(object? value)
    {
        var text = value switch
        {
            null or bool => null,
            string s => s,
            IEnumerable items => string.Join(", ", items.Cast<object?>().Select(i => Convert.ToString(i, CultureInfo.InvariantCulture))),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        };
        if (text is null) return value;

        var masked = redactor.Redact(text);
        return ReferenceEquals(masked, text) ? value : masked;
    }
}

/// <summary>
/// Stands in for a logged exception: its text is the original's type, message and stack trace, masked.
/// </summary>
public sealed class RedactedException : Exception
{
    private readonly string _text;

    /// <summary>
    /// Creates the stand-in.
    /// </summary>
    /// <param name="original">Logged exception.</param>
    /// <param name="redactor">Redactor.</param>
    public RedactedException(Exception original, LogRedactor redactor)
        : base(redactor.Redact($"{original.GetType().FullName}: {original.Message}"))
    {
        _text = redactor.RedactException(original);
    }

    /// <inheritdoc />
    public override string? StackTrace => null;

    /// <inheritdoc />
    public override string ToString() => _text;
}
