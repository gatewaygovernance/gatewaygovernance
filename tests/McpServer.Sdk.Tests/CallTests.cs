using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using McpServer.Sdk.Telemetry;
using McpServer.Sdk.Tests.Infrastructure;
using ModelContextProtocol.Client;
using Platform.Audit;
using Platform.Audit.Transports;

namespace McpServer.Sdk.Tests;

/// <summary>
/// MS-04, MS-07, MS-I05, MS-N01: an authorized call is projected per persona, audited with identities and data classes
/// but no content, and traced with the control-plane attributes and upstream time; a domain-system failure is classed
/// as upstream.
/// </summary>
public sealed class CallTests : IDisposable
{
    private readonly ReferenceConnector _connector = new();

    /// <summary>The audit event carries who, which tool, which data and the outcome, never the result.</summary>
    [Fact]
    public async Task Calls_AreAuditedWithoutContent()
    {
        var policy = _connector.GrantBoth();

        await CallAsync(ReferenceConnector.Member);
        var audit = await _connector.AuditEventAsync(e => e.Decision == AuditDecisions.Allow);

        Assert.Equal(("mcp-server", AuditEventTypes.McpServerCall, "claim_status", "claims-status-mcp"), (audit.Source, audit.EventType, audit.Tool, audit.ServerKey));
        Assert.Equal((policy.AgentId, ReferenceConnector.AgentPrincipal, "person-member", ReferenceConnector.Member), (audit.AgentId, audit.AgentPrincipal, audit.SubjectId, audit.Persona));
        Assert.Equal(["claims", "demographics"], audit.DataClasses);
        Assert.Equal(["claims"], audit.ObservedDataClasses);
        Assert.Equal(3, audit.RedactedSpans);
        Assert.NotNull(audit.TraceId);
        var text = JsonSerializer.Serialize(audit, AuditJson.Options);
        Assert.DoesNotContain("CLM00012345", text, StringComparison.Ordinal);
        Assert.DoesNotContain("paid", text, StringComparison.Ordinal);
    }

    /// <summary>Tool spans carry the control-plane attributes and continue the caller's trace (MS-I05).</summary>
    [Fact]
    public async Task Calls_AreTraced()
    {
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == McpServerTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);
        var policy = _connector.GrantBoth();
        var trace = ActivityTraceId.CreateRandom();
        await using (var client = await _connector.ConnectAsync(new Dictionary<string, string>
        {
            ["Authorization"] = $"Bearer {_connector.PersonToken(ReferenceConnector.Staff)}",
            ["X-Agent-Principal"] = ReferenceConnector.AgentPrincipal,
            ["traceparent"] = $"00-{trace}-{ActivitySpanId.CreateRandom()}-01",
        }))
        {
            await client.CallToolAsync("claim_status", new Dictionary<string, object?> { ["claimId"] = "CLM00012345" });
        }

        var span = Assert.Single(spans, s => (string?)s.GetTagItem(McpServerTelemetry.Tags.AgentId) == policy.AgentId.ToString());
        Assert.Equal("claim_status", span.GetTagItem(McpServerTelemetry.Tags.Tool));
        Assert.Equal("claims,demographics", span.GetTagItem(McpServerTelemetry.Tags.DataClasses));
        Assert.Equal(false, span.GetTagItem(McpServerTelemetry.Tags.Reidentified));
        Assert.Equal(1, span.GetTagItem(McpServerTelemetry.Tags.DeidentifiedFields));
        Assert.Equal(("allow", "ok"), (span.GetTagItem(McpServerTelemetry.Tags.Decision), span.GetTagItem(McpServerTelemetry.Tags.OutcomeClass)));
        Assert.NotNull(span.GetTagItem(McpServerTelemetry.Tags.UpstreamMs));
        Assert.NotNull(span.GetTagItem(McpServerTelemetry.Tags.SubjectPseudonym));
        Assert.NotEqual("person-pharmacy_user", span.GetTagItem(McpServerTelemetry.Tags.SubjectPseudonym));
        Assert.Equal(trace, span.TraceId);
    }

    /// <summary>A failing domain system makes the call an error classed as upstream, audited as such.</summary>
    [Fact]
    public async Task UpstreamFailures_AreClassedUpstream()
    {
        _connector.GrantBoth();
        _connector.ClaimsStatus = HttpStatusCode.ServiceUnavailable;

        await using var client = await _connector.ConnectAsync(ReferenceConnector.Staff);
        var result = await client.CallToolAsync("claim_status", new Dictionary<string, object?> { ["claimId"] = "CLM00012345" });
        var audit = await _connector.AuditEventAsync(e => e.Tool == "claim_status" && e.Decision == AuditDecisions.Error);

        Assert.True(result.IsError);
        Assert.True(audit.UpstreamMs > 0, $"upstream {audit.UpstreamMs}");
        Assert.Equal("upstream_unavailable", audit.Reason);
        Assert.Equal("The tool's upstream system is unavailable.", Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(result.Content)).Text);
    }

    /// <summary>An error result never carries the tool's own text or structured content: an exception message could hold regulated data.</summary>
    [Fact]
    public async Task ErrorResults_CarryOnlyAFixedMessage()
    {
        _connector.GrantBoth();

        await using var client = await _connector.ConnectAsync(ReferenceConnector.Staff);
        var result = await client.CallToolAsync("claim_status", new Dictionary<string, object?> { ["claimId"] = "not a claim" });

        Assert.True(result.IsError);
        Assert.Null(result.StructuredContent);
        Assert.Equal("The tool failed.", Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(result.Content)).Text);
    }

    /// <summary>The advertised output schema does not require projected fields, so projected results stay valid.</summary>
    [Fact]
    public async Task OutputSchemas_DoNotRequireProjectedFields()
    {
        _connector.GrantBoth();
        await using var client = await _connector.ConnectAsync(ReferenceConnector.Member);

        var tool = Assert.Single(await client.ListToolsAsync());
        var required = tool.ProtocolTool.OutputSchema!.Value.GetProperty("required").EnumerateArray().Select(r => r.GetString()).ToList();

        Assert.Equal(["claimId", "status", "amountBilled"], required);
    }

    /// <inheritdoc />
    public void Dispose() => _connector.Dispose();

    /// <summary>
    /// Calls <c>claim_status</c> as a persona.
    /// </summary>
    private async Task CallAsync(string persona)
    {
        await using var client = await _connector.ConnectAsync(persona);
        var result = await client.CallToolAsync("claim_status", new Dictionary<string, object?> { ["claimId"] = "CLM00012345" });
        Assert.NotEqual(true, result.IsError);
    }
}
