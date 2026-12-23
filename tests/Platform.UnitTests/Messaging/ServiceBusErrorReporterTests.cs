using System.Diagnostics.Metrics;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging;
using Platform.Messaging.Transports;

namespace Platform.UnitTests.Messaging;

/// <summary>
/// Service Bus processor errors are not swallowed (security audit 2026-11): a subscriber that stopped receiving
/// revocations or cache flushes must show in the logs and the metrics.
/// </summary>
public sealed class ServiceBusErrorReporterTests
{
    /// <summary>An error is logged at Error with its exception and counted by entity and source.</summary>
    [Fact]
    public async Task ProcessorError_IsLoggedAndCounted()
    {
        var logger = new RecordingLogger();
        using var reporter = new ServiceBusErrorReporter(logger);
        var counted = new List<(long Value, Dictionary<string, object?> Tags)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == ServiceBusErrorReporter.MeterName) l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) => counted.Add((value, tags.ToArray().ToDictionary(t => t.Key, t => t.Value))));
        listener.Start();
        var failure = new UnauthorizedAccessException("Listen claim missing.");

        await reporter.ReportAsync(new ProcessErrorEventArgs(failure, ServiceBusErrorSource.Receive, "ns.servicebus.windows.net", "contract-changed/subscriptions/mcp-gateway", "id", CancellationToken.None));

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Same(failure, entry.Exception);
        var (value, tags) = Assert.Single(counted);
        Assert.Equal(1, value);
        Assert.Equal("contract-changed/subscriptions/mcp-gateway", tags["entity"]);
        Assert.Equal("Receive", tags["source"]);
    }

    /// <summary>
    /// Records log entries.
    /// </summary>
    private sealed class RecordingLogger : ILogger
    {
        /// <summary>Entries written.</summary>
        public List<(LogLevel Level, Exception? Exception)> Entries { get; } = [];

        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <inheritdoc />
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, exception));
    }
}
