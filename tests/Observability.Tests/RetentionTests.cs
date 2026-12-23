using System.Net.Http.Json;
using System.Text.Json;
using Observability.Core.Model;
using Observability.Tests.Infrastructure;

namespace Observability.Tests;

/// <summary>
/// Retention tiers and the storage report (OB-O04, CP-O02), on a host of their own because purges span the schema.
/// </summary>
public sealed class RetentionTests(ObservabilityHost host) : IClassFixture<ObservabilityHost>
{
    /// <summary>Content clears first, debugging spans next, and audit-relevant spans last.</summary>
    [Fact]
    public async Task Purge_RemovesExpired()
    {
        var agent = host.Directory.Add("retained-agent");
        var trace = Otlp.TraceId();
        await host.IngestAsync(Otlp.Request(
            Otlp.Platform("llm-gateway", Otlp.Span(trace, "chat", Otlp.Llm(agent.Id, prompt: "Status?", completion: "Approved."))),
            Otlp.Platform("mcp-gateway", Otlp.Span(trace, "tools/call claims_lookup", Otlp.Tool(agent.Id))),
            Otlp.Workload("claims-assistant", Otlp.Span(trace, "invoke_agent claims", Otlp.Agent("claims")))));
        var now = DateTimeOffset.UtcNow;

        await host.Store.PurgeAsync(now.AddDays(8), CancellationToken.None);
        Assert.Empty(await host.Store.ContentAsync(trace, CancellationToken.None));
        Assert.Equal(3, (await host.Store.TraceAsync(trace, CancellationToken.None))!.Spans.Count);

        await host.Store.PurgeAsync(now.AddDays(31), CancellationToken.None);
        var kept = (await host.Store.TraceAsync(trace, CancellationToken.None))!.Spans;
        Assert.DoesNotContain(kept, s => s.Kind == SpanKinds.Agent);
        Assert.All(kept, s => Assert.Equal(RetentionClasses.Audit, s.RetentionClass));

        await host.Store.PurgeAsync(now.AddDays(2200), CancellationToken.None);
        Assert.Null(await host.Store.TraceAsync(trace, CancellationToken.None));
    }

    /// <summary>The storage report gives bytes and estimated cost per agent, with the retention in force.</summary>
    [Fact]
    public async Task StorageReport_IsPerAgent()
    {
        var agent = host.Directory.Add("stored-agent");
        await host.IngestAsync(Otlp.Request(Otlp.Platform("mcp-gateway", Otlp.Span(Otlp.TraceId(), "tools/call claims_lookup", Otlp.Tool(agent.Id)))));

        var report = JsonDocument.Parse(await host.As("ops", "Observability.Operator").GetStringAsync("/v1/reports/storage")).RootElement;
        Assert.Equal(2192, report.GetProperty("retention").GetProperty("auditDays").GetInt32());
        var line = report.GetProperty("agents").EnumerateArray().Single(a => a.GetProperty("agentId").GetString() == agent.Id.ToString());
        Assert.True(line.GetProperty("bytes").GetInt64() > 0);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await host.As("reader", "Observability.Reader").GetAsync("/v1/reports/storage")).StatusCode);
    }
}
