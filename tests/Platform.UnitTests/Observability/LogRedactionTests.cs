using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Observability.Logging;

namespace Platform.UnitTests.Observability;

/// <summary>
/// LG-05 and OB-I03: sensitive data that reaches a log line is masked before it leaves the process, while ordinary
/// operational text (ids, statuses, timestamps) is left alone.
/// </summary>
public sealed class LogRedactionTests
{
    /// <summary>Card numbers, SSNs and email addresses are masked; operational text is untouched.</summary>
    [Fact]
    public void Redactor_MasksSensitiveData_AndKeepsOperationalText()
    {
        var redactor = LogRedactor.Default;
        const string operational = "Provider binding openai/us-east for chat-large failed (Unavailable, status 503) at 2026-11-07T10:00:00Z; agent 3f2b1c9e-6d4a-4b7e-9f10-2a3b4c5d6e7f, trace 4bf92f3577b34da6a3ce929d0e0e4736.";

        var masked = redactor.Redact("Lookup failed for card 4111 1111 1111 1111, SSN 123-45-6789, member jane.doe@example.com");

        Assert.Equal(operational, redactor.Redact(operational));
        Assert.DoesNotContain("4111", masked, StringComparison.Ordinal);
        Assert.DoesNotContain("123-45-6789", masked, StringComparison.Ordinal);
        Assert.DoesNotContain("jane.doe@example.com", masked, StringComparison.Ordinal);
        Assert.Contains("[REDACTED:", masked, StringComparison.Ordinal);
    }

    /// <summary>The console formatter writes one masked JSON line, exception included.</summary>
    [Fact]
    public void ConsoleFormatter_WritesMaskedJson()
    {
        var formatter = new RedactingConsoleFormatter(LogRedactor.Default);
        using var writer = new StringWriter();
        var exception = new InvalidOperationException("Upstream echoed card 4111 1111 1111 1111");

        formatter.Write(new LogEntry<string>(LogLevel.Error, "Test", new EventId(7), "Call for SSN 123-45-6789 failed", exception, (state, _) => state), null, writer);

        var line = JsonDocument.Parse(writer.ToString()).RootElement;
        Assert.Equal("Error", line.GetProperty("level").GetString());
        Assert.DoesNotContain("123-45-6789", line.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("4111", line.GetProperty("exception").GetString(), StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", line.GetProperty("exception").GetString(), StringComparison.Ordinal);
    }
}
