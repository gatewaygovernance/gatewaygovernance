using Microsoft.Extensions.Logging.Abstractions;
using Platform.Audit;
using Platform.Audit.Transports;

namespace Platform.UnitTests.Audit;

/// <summary>
/// Event sink semantics (plan item 4.8): a fail-closed sink stops accepting at its backlog threshold and never drops;
/// a best-effort sink always accepts and drops on persistent failure. Recording never blocks.
/// </summary>
public sealed class EventSinkTests
{
    /// <summary>During an outage the fail-closed sink stops accepting at the threshold, then delivers everything on recovery.</summary>
    [Fact]
    public async Task FailClosed_StopsAcceptingAndLosesNothing()
    {
        var transport = new InMemoryEventTransport { Down = true };
        using var sink = Sink(transport, failClosed: true);
        await sink.StartAsync(CancellationToken.None);

        var recorded = 0;
        while (sink.IsAccepting && recorded < 100)
        {
            Assert.True(sink.TryRecord(Event()));
            recorded++;
            await Task.Delay(5);
        }

        Assert.False(sink.IsAccepting);
        transport.Down = false;
        Assert.True(await Eventually(() => transport.Delivered.Count == recorded && sink.IsAccepting));
        await sink.StopAsync(CancellationToken.None);
    }

    /// <summary>A best-effort sink keeps accepting and drops batches it cannot deliver.</summary>
    [Fact]
    public async Task BestEffort_KeepsAcceptingAndDrops()
    {
        var transport = new InMemoryEventTransport { Down = true };
        using var sink = Sink(transport, failClosed: false);
        await sink.StartAsync(CancellationToken.None);

        for (var i = 0; i < 30; i++) Assert.True(sink.TryRecord(Event()));

        Assert.True(sink.IsAccepting);
        Assert.True(await Eventually(() => sink.Backlog == 0));
        transport.Down = false;
        var marker = Event();
        sink.TryRecord(marker);
        Assert.True(await Eventually(() => transport.Delivered.Any(e => e.EventId == marker.EventId)));
        Assert.True(transport.Delivered.Count < 30);
        await sink.StopAsync(CancellationToken.None);
    }

    /// <summary>Invalid settings and a disabled audit transport are rejected.</summary>
    [Fact]
    public void Options_AreValidated()
    {
        Assert.Throws<InvalidOperationException>(() => new EventSinkOptions { Capacity = 10, FailClosedBacklog = 10 }.Validate("Audit"));
        Assert.Throws<InvalidOperationException>(() => new EventSinkOptions { Transport = EventTransportKind.EventHubs }.Validate("Audit"));
        Assert.Throws<InvalidOperationException>(() => new EventSinkOptions { Transport = EventTransportKind.Http, HttpEndpoint = "http://siem.test" }.Validate("Siem"));
    }

    /// <summary>Security relevance covers non-allow decisions, inspection violations and break-glass.</summary>
    [Fact]
    public void SecurityRelevance_IsDerivedFromTheDecision()
    {
        Assert.False(Event().IsSecurityRelevant);
        Assert.True((Event() with { Decision = AuditDecisions.Deny }).IsSecurityRelevant);
        Assert.True((Event() with { InspectionOutcome = "flagged" }).IsSecurityRelevant);
        Assert.False((Event() with { InspectionOutcome = "passed" }).IsSecurityRelevant);
        Assert.True((Event() with { BreakGlass = true }).IsSecurityRelevant);
    }

    /// <summary>
    /// A small sink for tests.
    /// </summary>
    private static EventSink Sink(InMemoryEventTransport transport, bool failClosed) => new(
        "test",
        new EventSinkOptions
        {
            Transport = EventTransportKind.InMemory,
            FailClosed = failClosed,
            Capacity = 20,
            FailClosedBacklog = 8,
            BatchSize = 4,
            FlushInterval = TimeSpan.FromMilliseconds(5),
            MaxRetryDelay = TimeSpan.FromMilliseconds(20),
            BestEffortAttempts = 2,
        },
        transport,
        NullLogger.Instance);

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
    /// Waits for a condition (up to five seconds).
    /// </summary>
    private static async Task<bool> Eventually(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !condition()) await Task.Delay(20);
        return condition();
    }
}
