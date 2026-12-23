using System.Text.Json;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Producer;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Audit;
using Platform.Audit.Transports;

namespace Platform.UnitTests.Audit;

/// <summary>
/// An event larger than the Event Hubs limit (security audit 2026-11): retrying it would stall the fail-closed audit
/// sink for every request, so it is shrunk and delivered, or dropped, and the rest of the batch still goes.
/// </summary>
public sealed class EventHubsTransportTests
{
    /// <summary>The Event Hubs standard tier limit.</summary>
    private const long Limit = 1024 * 1024;

    /// <summary>An oversized event is shortened and delivered with the rest of the batch, in one call.</summary>
    [Fact]
    public async Task OversizedEvent_IsShrunk_AndTheBatchIsDelivered()
    {
        var producer = new FakeProducer(Limit);
        await using var transport = new EventHubsTransport(producer, NullLogger.Instance);
        var huge = Event() with { Method = new string('<', 600_000), Before = new string('x', 2_000_000), DataClasses = Enumerable.Repeat("phi", 10_000).ToList() };
        var small = Event();

        await transport.SendAsync([small, huge, Event()], CancellationToken.None);

        var delivered = producer.Sent.SelectMany(b => b).Select(d => JsonSerializer.Deserialize<AuditEvent>(d.EventBody.ToArray(), AuditJson.Options)!).ToList();
        Assert.Equal(3, delivered.Count);
        Assert.Contains(delivered, e => e.EventId == small.EventId);
        var shrunk = Assert.Single(delivered, e => e.EventId == huge.EventId);
        Assert.Equal(AuditEventShrinker.MaxStringLength, shrunk.Method!.Length);
        Assert.Equal(AuditEventShrinker.MaxItems, shrunk.DataClasses.Count);
        Assert.Equal((huge.Decision, huge.Source), (shrunk.Decision, shrunk.Source));
    }

    /// <summary>An event that does not fit even shrunk is dropped rather than failing the batch forever.</summary>
    [Fact]
    public async Task EventThatNeverFits_IsDropped_NotRetried()
    {
        var producer = new FakeProducer(limit: 200);
        await using var transport = new EventHubsTransport(producer, NullLogger.Instance);

        await transport.SendAsync([Event() with { Before = new string('x', 10_000) }], CancellationToken.None);

        Assert.Empty(producer.Sent);
    }

    /// <summary>Even at the worst JSON escaping, a shrunk event fits the Event Hubs limit.</summary>
    [Fact]
    public void ShrunkEvent_FitsTheLimit_AtWorstCaseEscaping()
    {
        var everything = new string('<', 100_000);
        var lists = Enumerable.Repeat(everything, 1_000).ToList();
        var worst = Event() with
        {
            Reason = everything, TraceId = everything, Environment = everything, AgentPrincipal = everything, AgentProvider = everything,
            SubjectId = everything, SubjectProvider = everything, Persona = everything, Method = everything, Tool = everything,
            ServerKey = everything, ServerVersion = everything, DataClasses = lists, SensitiveCategories = lists, ObservedDataClasses = lists,
            InspectionOutcome = everything, InspectionViolations = Enumerable.Range(0, 1_000).ToDictionary(i => $"{i}{everything}", _ => 1),
            EnforcementLevel = everything, ComplianceProfiles = lists, SourceAddress = everything, ActorId = everything, EntityType = everything,
            EntityId = everything, Before = everything, After = everything, ChainHash = everything, CredentialKind = everything,
            CredentialId = everything, Operation = everything, Model = everything, ModelVersion = everything, ProviderBinding = everything,
            UpstreamModel = everything, FinishReason = everything, Currency = everything, RequestId = everything, PromptVersion = everything,
        };

        Assert.True(JsonSerializer.SerializeToUtf8Bytes(AuditEventShrinker.Shrink(worst), AuditJson.Options).Length < Limit * 9 / 10);
    }

    /// <summary>
    /// An allowed request event.
    /// </summary>
    private static AuditEvent Event() => new()
    {
        Source = "test",
        EventType = AuditEventTypes.McpRequest,
        Decision = AuditDecisions.Allow,
        Timestamp = DateTimeOffset.UtcNow,
    };

    /// <summary>
    /// A producer whose batches hold events up to a byte limit and that records what it sends.
    /// </summary>
    /// <param name="limit">Batch size limit in bytes.</param>
    private sealed class FakeProducer(long limit) : EventHubProducerClient
    {
        private readonly Dictionary<EventDataBatch, List<EventData>> _contents = [];

        /// <summary>Batches sent, by their events.</summary>
        public List<List<EventData>> Sent { get; } = [];

        /// <inheritdoc />
        public override ValueTask<EventDataBatch> CreateBatchAsync(CancellationToken cancellationToken = default)
        {
            var store = new List<EventData>();
            var size = 0L;
            var batch = EventHubsModelFactory.EventDataBatch(limit, store, new CreateBatchOptions(), e =>
            {
                if (size + e.EventBody.ToMemory().Length > limit) return false;
                size += e.EventBody.ToMemory().Length;
                return true;
            });
            _contents[batch] = store;
            return ValueTask.FromResult(batch);
        }

        /// <inheritdoc />
        public override Task SendAsync(EventDataBatch eventBatch, CancellationToken cancellationToken = default)
        {
            Sent.Add([.. _contents[eventBatch]]);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
