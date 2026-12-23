using System.Net;
using System.Text.Json.Nodes;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;
using Platform.Messaging;

namespace Gateway.IntegrationTests;

/// <summary>
/// Per-tool and per-agent rate ceilings (rate-limits): 429 with Retry-After, sponsor alert, and auto-suspension after
/// repeated breaches.
/// </summary>
public sealed class RateLimitTests : GatewayTestBase
{
    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["RateLimiting:AutoSuspendAfterBreaches"] = "2",
    };

    /// <summary>The contract's per-tool ceiling is enforced, alerts the sponsor, and repeated breaches suspend the agent.</summary>
    [Fact]
    public async Task Ceiling_Throttles_Alerts_AndAutoSuspends()
    {
        Gateway.Policies.Set(TestPolicies.ClaimsAgent("spn-rate", toolCallsPerMinute: 2));
        var client = Gateway.Agent("spn-rate");
        await client.InitializeAsync();
        await using var alerts = new EventProbe(Gateway.Services, IntegrationTopics.SponsorAlerts);

        var first = await Call(client);
        var second = await Call(client);
        var breach = await Call(client);
        var secondBreach = await Call(client);
        var suspended = await Call(client);

        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(HttpStatusCode.OK, second.Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, breach.Status);
        Assert.Equal("rate_limited", breach.Reason);
        Assert.NotNull(breach.Headers.RetryAfter);
        Assert.Equal(HttpStatusCode.TooManyRequests, secondBreach.Status);
        Assert.Equal("agent_suspended", suspended.Reason);
        Assert.True(await EventProbe.EventuallyAsync(() =>
            probe(alerts, "rate_limit_breach") && probe(alerts, "agent_auto_suspended")));
        Assert.Single(alerts.Events, e => e.Payload.Contains("rate_limit_breach"));

        static bool probe(EventProbe p, string kind) => p.Events.Any(e => e.Payload.Contains(kind));
    }

    /// <summary>Requests that target no capability (here tools/list) are held to the agent-wide ceiling too.</summary>
    [Fact]
    public async Task ProtocolRequests_HaveACeiling()
    {
        Gateway.Policies.Set(TestPolicies.ClaimsAgent("spn-rate-list") with { AgentCallsPerMinute = 3 });
        var client = Gateway.Agent("spn-rate-list");
        await client.InitializeAsync();

        var replies = new List<McpReply>();
        for (var i = 0; i < 4; i++) replies.Add(await client.ListToolsAsync());

        var refused = replies.First(r => r.Status != HttpStatusCode.OK);
        Assert.Equal((HttpStatusCode.TooManyRequests, "rate_limited"), (refused.Status, refused.Reason));
    }

    /// <summary>
    /// Calls the granted tool once.
    /// </summary>
    private static Task<McpReply> Call(McpTestClient client) => client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C1" });
}
