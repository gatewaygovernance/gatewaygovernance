using System.Net;
using System.Text.Json.Nodes;
using System.Diagnostics.Metrics;
using Gateway.Core;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.Transport.Endpoints;

namespace Gateway.IntegrationTests;

/// <summary>
/// MS-N07: a long-running tool's progress reaches the agent while the call runs, under the agent's own progress
/// token, with each message inspected like a result; the final result follows on the same stream.
/// </summary>
public sealed class ProgressTests : GatewayTestBase
{
    /// <summary>Progress is streamed and inspected, then the result arrives as the last event.</summary>
    [Fact]
    public async Task Progress_IsStreamedInspectedAndFollowedByTheResult()
    {
        Backend.ProgressMessages = ["Looking up the claim", "Matched MRN: 00123456"];
        var client = await InitializedAgentAsync();

        var reply = await client.SendAsync("tools/call", new JsonObject
        {
            ["name"] = "claims_lookup",
            ["arguments"] = new JsonObject { ["claimId"] = "C12345678" },
            ["_meta"] = new JsonObject { ["progressToken"] = "agent-token-1" },
        });

        var events = (reply.Text ?? string.Empty).Split('\n')
            .Where(l => l.StartsWith("data:", StringComparison.Ordinal))
            .Select(l => JsonNode.Parse(l[5..])!.AsObject())
            .ToList();
        var progress = events.Where(e => e["method"]?.ToString() == "notifications/progress").Select(e => e["params"]!).ToList();

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal(2, progress.Count);
        Assert.All(progress, p => Assert.Equal("agent-token-1", p["progressToken"]!.ToString()));
        Assert.Equal("Looking up the claim", progress[0]["message"]!.ToString());
        Assert.DoesNotContain("00123456", progress[1]["message"]?.ToString() ?? string.Empty, StringComparison.Ordinal);
        Assert.NotNull(events[^1]["result"]);
    }

    /// <summary>Without a progress token the response is a plain JSON body, as before.</summary>
    [Fact]
    public async Task NoProgressToken_KeepsAJsonResponse()
    {
        Backend.ProgressMessages = ["Looking up the claim"];
        var client = await InitializedAgentAsync();

        var reply = await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C12345678" });

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.DoesNotContain("notifications/progress", reply.Text ?? string.Empty, StringComparison.Ordinal);
        Assert.NotNull(reply.Body?["result"]);
    }
}

/// <summary>
/// The progress relay's limit bounds inspection work too. Runs alone, because a meter listener sees inspections from
/// every test in the process.
/// </summary>
[Collection(TelemetryCollection.Name)]
public sealed class ProgressLimitTests : GatewayTestBase
{
    /// <summary>Progress past the relay's limit is dropped before inspection, so a chatty server cannot multiply the work.</summary>
    [Fact]
    public async Task ProgressPastTheRelayLimit_IsNotInspected()
    {
        Backend.ProgressMessages = Enumerable.Repeat("Matched MRN: 00123456", SseProgressRelay.MaxNotifications + 20).ToList();
        var client = await InitializedAgentAsync();
        var inspections = 0;
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == GatewayTelemetry.SourceName && instrument.Name == "mcp_gateway.inspection.outcomes") l.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref inspections, (int)value));
        listener.Start();

        var reply = await client.SendAsync("tools/call", new JsonObject
        {
            ["name"] = "claims_lookup",
            ["arguments"] = new JsonObject { ["claimId"] = "C12345678" },
            ["_meta"] = new JsonObject { ["progressToken"] = "agent-token-1" },
        });

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal(SseProgressRelay.MaxNotifications + 1, inspections);
    }
}
