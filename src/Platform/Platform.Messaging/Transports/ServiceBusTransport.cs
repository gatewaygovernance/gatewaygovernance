using System.Collections.Concurrent;
using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging;

namespace Platform.Messaging.Transports;

/// <summary>
/// Azure Service Bus transport. Authenticates with managed identity (<see cref="DefaultAzureCredential"/>) unless an
/// emulator connection string is configured. Failed handlers abandon the message; Service Bus dead-letters it after
/// the subscription's max delivery count. Processor errors are logged and counted (<see cref="ServiceBusErrorReporter"/>).
/// </summary>
public sealed class ServiceBusTransport : IIntegrationEventTransport, IAsyncDisposable
{
    private readonly ServiceBusClient _client;
    private readonly ConcurrentDictionary<string, ServiceBusSender> _senders = new();
    private readonly ServiceBusErrorReporter _errors;

    /// <summary>
    /// Creates the transport from options.
    /// </summary>
    /// <param name="options">Messaging options.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="InvalidOperationException">When neither a namespace nor a connection string is configured.</exception>
    public ServiceBusTransport(MessagingOptions options, ILogger<ServiceBusTransport> logger)
    {
        _errors = new ServiceBusErrorReporter(logger);
        _client = options switch
        {
            { ServiceBusNamespace: { Length: > 0 } ns } => new ServiceBusClient(ns, new DefaultAzureCredential()),
            { ServiceBusConnectionString: { Length: > 0 } cs } => new ServiceBusClient(cs),
            _ => throw new InvalidOperationException("Messaging:ServiceBusNamespace (or an emulator connection string) is required."),
        };
    }

    /// <inheritdoc />
    public Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        var sender = _senders.GetOrAdd(integrationEvent.Topic, _client.CreateSender);
        var message = new ServiceBusMessage(integrationEvent.Payload)
        {
            MessageId = integrationEvent.Id.ToString(),
            Subject = integrationEvent.Type,
            ContentType = "application/json",
            ApplicationProperties = { ["occurredAt"] = integrationEvent.OccurredAt.ToString("O") },
        };
        return sender.SendMessageAsync(message, cancellationToken);
    }

    /// <inheritdoc />
    public async Task SubscribeAsync(
        string topic,
        string subscription,
        Func<IntegrationEvent, CancellationToken, Task> handler,
        CancellationToken cancellationToken)
    {
        await using var processor = _client.CreateProcessor(topic, subscription, new ServiceBusProcessorOptions { AutoCompleteMessages = false });
        processor.ProcessMessageAsync += async args =>
        {
            var occurredAt = args.Message.ApplicationProperties.TryGetValue("occurredAt", out var value)
                ? DateTimeOffset.Parse((string)value)
                : args.Message.EnqueuedTime;
            var integrationEvent = new IntegrationEvent(
                Guid.Parse(args.Message.MessageId), topic, args.Message.Subject, occurredAt, args.Message.Body.ToString());
            await handler(integrationEvent, args.CancellationToken);
            await args.CompleteMessageAsync(args.Message, args.CancellationToken);
        };
        processor.ProcessErrorAsync += _errors.ReportAsync;

        await processor.StartProcessingAsync(cancellationToken);
        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }

        await processor.StopProcessingAsync(CancellationToken.None);
    }

    /// <summary>
    /// Disposes senders and the client.
    /// </summary>
    /// <returns>A task completing when resources are released.</returns>
    public async ValueTask DisposeAsync()
    {
        foreach (var sender in _senders.Values) await sender.DisposeAsync();
        await _client.DisposeAsync();
        _errors.Dispose();
    }
}
