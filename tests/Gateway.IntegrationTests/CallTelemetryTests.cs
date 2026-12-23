using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.IntegrationTests.Infrastructure;
using OpenTelemetry.Trace;
using Platform.Observability;

namespace Gateway.IntegrationTests;

/// <summary>
/// ADR-0014 through the gateway: the call span is named for the method and tool, carries the agent, server, decision
/// and outcome class, and records the subject only as a pseudonym; a denied call is marked as sampled.
/// </summary>
[Collection(TelemetryCollection.Name)]
public sealed class CallTelemetryTests : GatewayTestBase, IDisposable
{
    private readonly ConcurrentQueue<Activity> _spans = new();
    private readonly ActivityListener _listener;

    /// <summary>
    /// Listens to gateway spans, recording without sampling so the test sees what the audit stage marks.
    /// </summary>
    public CallTelemetryTests()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == GatewayTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = _spans.Enqueue,
        };
        ActivitySource.AddActivityListener(_listener);
    }

    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["Telemetry:SubjectHmacKey"] = "test-telemetry-key-that-is-at-least-32-bytes",
    };

    /// <summary>An allowed tool call and a refused one each produce an attributed call span.</summary>
    [Fact]
    public async Task CallSpans_CarryAttributes()
    {
        var client = await InitializedAgentAsync();
        await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C12345678" });
        await client.CallToolAsync("formulary_search", new JsonObject { ["ndc"] = "1" });

        var allowed = Span("tools/call claims_lookup");
        Assert.Equal("allow", allowed.GetTagItem("mcp_gateway.decision"));
        Assert.Equal("ok", allowed.GetTagItem("mcp_gateway.outcome.class"));
        Assert.Equal("execute_tool", allowed.GetTagItem("gen_ai.operation.name"));
        Assert.NotNull(allowed.GetTagItem("mcp_gateway.server.key"));
        Assert.NotNull(allowed.GetTagItem("mcp_gateway.tool.schema_hash"));
        var pseudonym = Assert.IsType<string>(allowed.GetTagItem("mcp_gateway.subject.pseudonym"));
        Assert.Equal(32, pseudonym.Length);
        Assert.DoesNotContain(allowed.Tags, t => t.Value == "human-1");

        var refused = _spans.Single(s => (string?)s.GetTagItem("mcp.method.name") == "tools/call" && (string?)s.GetTagItem("mcp_gateway.decision") != "allow");
        Assert.NotEqual("ok", refused.GetTagItem("mcp_gateway.outcome.class"));
        Assert.Equal(ActivityStatusCode.Error, refused.Status);
        Assert.True(refused.Recorded);
    }

    /// <summary>EP-I01: the agent's W3C trace context continues to the MCP server, so one trace id spans the call.</summary>
    [Fact]
    public async Task TraceContext_ReachesTheMcpServer()
    {
        var client = await InitializedAgentAsync();
        var traceId = ActivityTraceId.CreateRandom().ToHexString();
        client.Headers["traceparent"] = $"00-{traceId}-{ActivitySpanId.CreateRandom().ToHexString()}-01";

        await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C12345678" });

        Assert.Contains(Backend.TraceParents, t => t.StartsWith($"00-{traceId}-", StringComparison.Ordinal));
    }

    /// <summary>A zero ratio records without sampling; a sampled parent is honoured.</summary>
    [Fact]
    public void Sampler_RecordsUnsampledTraces()
    {
        var sampler = new GatewaySampler(0);
        var root = new SamplingParameters(default, ActivityTraceId.CreateRandom(), "POST", ActivityKind.Server);
        var sampledParent = new SamplingParameters(
            new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded), ActivityTraceId.CreateRandom(), "child", ActivityKind.Internal);

        Assert.Equal(SamplingDecision.RecordOnly, sampler.ShouldSample(root).Decision);
        Assert.Equal(SamplingDecision.RecordAndSample, sampler.ShouldSample(sampledParent).Decision);
        Assert.Equal(SamplingDecision.RecordAndSample, new GatewaySampler(1).ShouldSample(root).Decision);
    }

    /// <inheritdoc />
    public void Dispose() => _listener.Dispose();

    /// <summary>
    /// Returns the span with a display name.
    /// </summary>
    private Activity Span(string name) => _spans.Single(s => s.DisplayName == name);
}

/// <summary>
/// Runs span-listening tests alone, because an activity listener sees spans from every test in the process.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TelemetryCollection
{
    /// <summary>Collection name.</summary>
    public const string Name = "telemetry";
}
