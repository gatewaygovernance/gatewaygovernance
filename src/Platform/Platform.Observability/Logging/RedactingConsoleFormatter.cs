using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;

namespace Platform.Observability.Logging;

/// <summary>
/// Console output for containers, whose standard output the logging platform collects: one JSON object per line with
/// the time, level, category, event id, trace and span ids (so a log links to its trace), and the message and
/// exception masked by <see cref="LogRedactor"/>.
/// </summary>
/// <param name="redactor">Redactor.</param>
public sealed class RedactingConsoleFormatter(LogRedactor redactor) : ConsoleFormatter(FormatterName)
{
    /// <summary>Formatter name (<c>Logging:Console:FormatterName</c>).</summary>
    public const string FormatterName = "redacted-json";

    /// <inheritdoc />
    public override void Write<TState>(in LogEntry<TState> logEntry, IExternalScopeProvider? scopeProvider, TextWriter textWriter)
    {
        var message = logEntry.Formatter?.Invoke(logEntry.State, logEntry.Exception);
        if (message is null && logEntry.Exception is null) return;

        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("timestamp", DateTimeOffset.UtcNow);
            json.WriteString("level", logEntry.LogLevel.ToString());
            json.WriteString("category", logEntry.Category);
            json.WriteNumber("eventId", logEntry.EventId.Id);
            if (Activity.Current is { } activity)
            {
                json.WriteString("traceId", activity.TraceId.ToHexString());
                json.WriteString("spanId", activity.SpanId.ToHexString());
            }

            json.WriteString("message", redactor.Redact(message));
            if (logEntry.Exception is { } exception) json.WriteString("exception", redactor.RedactException(exception));
            json.WriteEndObject();
        }

        textWriter.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
    }
}
