using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Logs;
using Platform.Observability;
using Platform.Observability.Logging;

namespace Platform.UnitTests.Observability;

/// <summary>
/// OTLP log redaction (security audit 2026-11): attributes that are not strings are masked through their text, scopes
/// are never exported because they cannot be masked, and no platform host can turn redaction off.
/// </summary>
public sealed class LogProcessorRedactionTests
{
    /// <summary>A number, an object and a list carrying sensitive data are masked; plain values keep their type.</summary>
    [Fact]
    public void NonStringAttributes_AreMasked()
    {
        var attributes = Log(logger => logger.LogWarning(
            "Lookup {Card} for {Member} with {Emails}, attempt {Attempt}, ok {Ok}",
            4111111111111111L, new Member("jane.doe@example.com"), new[] { "john@example.com" }, 3, true));

        Assert.DoesNotContain("4111111111111111", attributes["Card"]?.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("jane.doe@example.com", attributes["Member"]?.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("john@example.com", attributes["Emails"]?.ToString(), StringComparison.Ordinal);
        Assert.Equal(3, attributes["Attempt"]);
        Assert.Equal(true, attributes["Ok"]);
    }

    /// <summary>Scopes are not exported, even when a deployer asks for them.</summary>
    [Fact]
    public void Scopes_AreNotExported()
    {
        var services = new ServiceCollection();
        services.AddPlatformObservability(new ConfigurationBuilder().Build(), "test");
        services.Configure<OpenTelemetryLoggerOptions>(options => options.IncludeScopes = true);

        using var provider = services.BuildServiceProvider();

        Assert.False(provider.GetRequiredService<IOptions<OpenTelemetryLoggerOptions>>().Value.IncludeScopes);
    }

    /// <summary>A platform host refuses to start with redaction turned off.</summary>
    [Fact]
    public void Redaction_CannotBeTurnedOff()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [ObservabilityExtensions.RedactLogsKey] = "false" }).Build();

        var error = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddPlatformObservability(configuration, "mcp-gateway"));
        Assert.Contains("cannot be turned off", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Logs through the redacting processor and returns the attributes the exporter would see.
    /// </summary>
    private static Dictionary<string, object?> Log(Action<ILogger> write)
    {
        var capture = new Capture();
        using (var factory = LoggerFactory.Create(builder => builder.AddOpenTelemetry(options =>
        {
            options.AddProcessor(new RedactingLogProcessor(LogRedactor.Default));
            options.AddProcessor(capture);
        })))
        {
            write(factory.CreateLogger("Test"));
        }

        return capture.Attributes;
    }

    /// <summary>
    /// A domain object whose text carries an email address.
    /// </summary>
    /// <param name="Email">Email address.</param>
    private sealed record Member(string Email);

    /// <summary>
    /// Copies the attributes of the last record it sees (records are pooled, so they are copied at once).
    /// </summary>
    private sealed class Capture : BaseProcessor<LogRecord>
    {
        /// <summary>Attributes of the last record.</summary>
        public Dictionary<string, object?> Attributes { get; } = [];

        /// <inheritdoc />
        public override void OnEnd(LogRecord data)
        {
            foreach (var (key, value) in data.Attributes ?? []) Attributes[key] = value;
        }
    }
}
