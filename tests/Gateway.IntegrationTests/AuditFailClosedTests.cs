using System.Net;
using System.Text.Json.Nodes;
using Gateway.IntegrationTests.Infrastructure;
using Platform.Audit;

namespace Gateway.IntegrationTests;

/// <summary>
/// Audit is a control (plan item 4.8, principle 8): when the audit pipeline is down and the buffer backs up past its
/// threshold, the gateway refuses requests (<c>audit_unavailable</c>); when it recovers, the backlog drains and service
/// resumes without losing events.
/// </summary>
public sealed class AuditFailClosedTests : GatewayTestBase
{
    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["Audit:Capacity"] = "50",
        ["Audit:FailClosedBacklog"] = "5",
        ["Audit:BatchSize"] = "2",
        ["Audit:MaxRetryDelay"] = "00:00:00.050",
    };

    /// <summary>An audit outage beyond the buffer stops traffic; recovery resumes it with every event delivered.</summary>
    [Fact]
    public async Task AuditOutage_FailsClosedThenRecovers()
    {
        var audit = new AuditProbe(Gateway.Services);
        audit.Audit.Down = true;

        McpReply? refused = null;
        var sent = 0;
        for (; sent < 40 && refused is null; sent++)
        {
            var reply = await InitializeOnceAsync();
            if (reply.Status == HttpStatusCode.ServiceUnavailable) refused = reply;
        }

        Assert.Equal("audit_unavailable", refused?.Reason);

        audit.Audit.Down = false;
        Assert.True(await EventProbe.EventuallyAsync(() => audit.AuditSink.Backlog == 0 && audit.Audit.Delivered.Count(e => e.EventType == AuditEventTypes.McpRequest) == sent - 1));
        Assert.Equal(HttpStatusCode.OK, (await InitializeOnceAsync()).Status);
    }

    /// <summary>
    /// Sends a single <c>initialize</c> request (one audit event per accepted request).
    /// </summary>
    private Task<McpReply> InitializeOnceAsync() => Gateway.Agent(AgentPrincipal).SendAsync("initialize", new JsonObject
    {
        ["protocolVersion"] = "2025-11-25",
        ["capabilities"] = new JsonObject(),
        ["clientInfo"] = new JsonObject { ["name"] = "audit-test", ["version"] = "1" },
    });
}
