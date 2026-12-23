using Observability.Core.Model;
using Observability.Tests.Infrastructure;

namespace Observability.Tests;

/// <summary>
/// Security audit regressions for ingestion and access: bytes PostgreSQL cannot store never fail an export, content
/// under any attribute name stays out of the generic store, a workload cannot pre-empt or outweigh platform spans, and
/// searches are audited with what they looked for.
/// </summary>
public sealed class HardeningTests(ObservabilityHost host) : IClassFixture<ObservabilityHost>
{
    private readonly ObservabilityHost _host = host;

    /// <summary>A NUL character or a lone surrogate in a name or value is stored without them, and the export succeeds.</summary>
    [Fact]
    public async Task UnstorableCharacters_DoNotFailTheExport()
    {
        var agent = _host.Directory.Add("nul-agent");
        var trace = Otlp.TraceId();
        var attributes = Otlp.Tool(agent.Id);
        attributes["mcp_gateway.custom"] = "a\0b\uD800c";

        await _host.IngestAsync(Otlp.Request(Otlp.Platform("mcp-gateway", Otlp.Span(trace, "tools/call\0 claims_lookup", attributes))));

        var span = (await _host.Store.TraceAsync(trace, CancellationToken.None))!.Spans.Single();
        Assert.Equal("tools/call claims_lookup", span.Name);
        Assert.Equal("ab�c", span.Attributes["mcp_gateway.custom"]);
    }

    /// <summary>A workload span that claimed a gateway span's ids first is replaced by the platform span.</summary>
    [Fact]
    public async Task PlatformSpans_ReplaceWorkloadClaims()
    {
        var agent = _host.Directory.Add("preempt-agent");
        var trace = Otlp.TraceId();
        var span = Otlp.SpanId();
        await _host.IngestAsync(Otlp.Request(Otlp.Workload("mcp-server", Otlp.Span(trace, "tools/call claims_lookup", Otlp.Tool(agent.Id), spanId: span))));
        await _host.IngestAsync(Otlp.Request(Otlp.Platform("mcp-gateway", Otlp.Span(trace, "tools/call claims_lookup", Otlp.Tool(agent.Id, decision: "deny"), spanId: span))));
        await _host.IngestAsync(Otlp.Request(Otlp.Workload("mcp-server", Otlp.Span(trace, "tools/call claims_lookup", Otlp.Tool(agent.Id), spanId: span))));

        var stored = (await _host.Store.TraceAsync(trace, CancellationToken.None))!.Spans.Single();
        Assert.Equal((SourceTrust.Platform, "deny"), (stored.Trust, stored.Decision));
    }

    /// <summary>Workload spans cannot drive an agent's signals: unverified traces and workload guardrail claims do not count.</summary>
    [Fact]
    public async Task WorkloadSpans_DoNotDriveSignals()
    {
        var agent = _host.Directory.Add("signal-agent");
        var blocked = new Dictionary<string, object>(Otlp.Llm(agent.Id, inspection: "block"));
        var verified = Otlp.TraceId();
        await _host.IngestAsync(Otlp.Request(
            Otlp.Platform("llm-gateway", Otlp.Span(verified, "chat", Otlp.Llm(agent.Id))),
            Otlp.Workload("claims-assistant", Otlp.Span(verified, "chat", blocked))));
        await _host.IngestAsync(Otlp.Request(Otlp.Workload("forger", Otlp.Span(Otlp.TraceId(), "chat", blocked))));

        var now = DateTimeOffset.UtcNow;
        var counts = await _host.Store.SignalsAsync(agent.Id, now.AddHours(-1), now.AddHours(1), CancellationToken.None);

        Assert.Equal(1, counts.Traces);
        Assert.Equal(0, counts.GuardrailBlocks);
    }

    /// <summary>A search's audit event records what was looked for, so the SIEM shows whose activity was viewed.</summary>
    [Fact]
    public async Task Searches_AreAuditedWithTheirCriteria()
    {
        var subject = $"p-{Guid.NewGuid():N}"[..18];
        await _host.As("searcher", "Observability.Operator").GetAsync($"/v1/traces?subject={subject}&persona=member");

        var audit = await _host.AuditEventAsync(e => e.Operation == "trace.search" && e.ActorId == "searcher" && e.After?.Contains(subject, StringComparison.Ordinal) == true);
        Assert.Contains("\"persona\":\"member\"", audit.After, StringComparison.Ordinal);
    }
}
