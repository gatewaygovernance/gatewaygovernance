using System.Diagnostics.Metrics;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging;

namespace Platform.Messaging.Transports;

/// <summary>
/// Reports the errors a Service Bus processor raises (lost connection, authorization, a handler that threw): each is
/// logged at Error and counted in <c>platform_messaging.receive.errors</c> by entity and error source, so a subscriber
/// that silently stopped receiving (a revocation or a cache flush that never arrives) is visible.
/// </summary>
public sealed class ServiceBusErrorReporter : IDisposable
{
    /// <summary>Meter of the messaging transports.</summary>
    public const string MeterName = "Platform.Messaging";

    private readonly ILogger _logger;
    private readonly Meter _meter = new(MeterName);
    private readonly Counter<long> _errors;

    /// <summary>
    /// Creates the reporter.
    /// </summary>
    /// <param name="logger">Logger.</param>
    public ServiceBusErrorReporter(ILogger logger)
    {
        _logger = logger;
        _errors = _meter.CreateCounter<long>("platform_messaging.receive.errors");
    }

    /// <summary>
    /// Logs and counts one processor error.
    /// </summary>
    /// <param name="args">The processor's error.</param>
    /// <returns>A completed task.</returns>
    public Task ReportAsync(ProcessErrorEventArgs args)
    {
        _errors.Add(1, new KeyValuePair<string, object?>("entity", args.EntityPath), new KeyValuePair<string, object?>("source", args.ErrorSource.ToString()));
        _logger.LogError(args.Exception, "Service Bus processor error on {Entity} ({ErrorSource}).", args.EntityPath, args.ErrorSource);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose() => _meter.Dispose();
}
