using System.Net;
using System.Net.Http.Json;
using Observability.Core.Model;
using Observability.Core.Packs;
using Observability.Tests.Infrastructure;
using Platform.Audit;

namespace Observability.Tests;

/// <summary>
/// Role-based, sponsor-scoped and audited access (OB-O03, OB-S02, CP-05).
/// </summary>
public sealed class AccessTests(ObservabilityHost host) : IClassFixture<ObservabilityHost>
{
    /// <summary>A sponsor sees only their agents; a reader with no person record sees nothing.</summary>
    [Fact]
    public async Task Sponsors_SeeOnlyTheirAgents()
    {
        var sponsor = host.Directory.Person("sponsor-a");
        var mine = host.Directory.Add("mine", sponsor);
        var theirs = host.Directory.Add("theirs");
        string myTrace = Otlp.TraceId(), theirTrace = Otlp.TraceId();
        await host.IngestAsync(Otlp.Request(Otlp.Platform("mcp-gateway",
            Otlp.Span(myTrace, "tools/call claims_lookup", Otlp.Tool(mine.Id)),
            Otlp.Span(theirTrace, "tools/call claims_lookup", Otlp.Tool(theirs.Id)))));

        var reader = host.As("sponsor-a", "Observability.Reader");
        var visible = (await reader.GetFromJsonAsync<List<TraceSummary>>("/v1/traces?limit=500"))!.Select(t => t.TraceId).ToList();
        Assert.Contains(myTrace, visible);
        Assert.DoesNotContain(theirTrace, visible);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/v1/traces/{theirTrace}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/v1/agents/{theirs.Id}/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"/v1/agents/{mine.Id}/dashboard")).StatusCode);

        Assert.Empty((await host.As("stranger", "Observability.Reader").GetFromJsonAsync<List<TraceSummary>>("/v1/traces"))!);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.As("sponsor-a").GetAsync("/v1/traces")).StatusCode);
    }

    /// <summary>Content needs the content role on top of scope, and every view, allowed or refused, is audited with the viewer.</summary>
    [Fact]
    public async Task Content_NeedsTheContentRoleAndIsAudited()
    {
        var sponsor = host.Directory.Person("sponsor-c");
        var agent = host.Directory.Add("content-agent", sponsor);
        var trace = Otlp.TraceId();
        await host.IngestAsync(Otlp.Request(Otlp.Platform("llm-gateway", Otlp.Span(trace, "chat", Otlp.Llm(agent.Id, prompt: "Status?", completion: "Approved.")))));

        Assert.Equal(HttpStatusCode.Forbidden, (await host.As("sponsor-c", "Observability.Reader").GetAsync($"/v1/traces/{trace}/content")).StatusCode);
        await host.AuditEventAsync(e => e.Operation == "content.view" && e.Decision == AuditDecisions.Deny && e.TraceId == trace && e.ActorId == "sponsor-c");

        var content = (await host.As("sponsor-c", "Observability.Reader", "Observability.ContentReader").GetFromJsonAsync<List<SpanContentView>>($"/v1/traces/{trace}/content"))!;
        Assert.Equal("Approved.", content.Single().Output);
        var audit = await host.AuditEventAsync(e => e.Operation == "content.view" && e.Decision == AuditDecisions.Allow && e.TraceId == trace);
        Assert.Equal("sponsor-c", audit.ActorId);
        Assert.Equal(AuditEventTypes.ObservabilityAccess, audit.EventType);
        Assert.Equal(agent.Id, audit.AgentId);

        Assert.Equal(HttpStatusCode.NotFound, (await host.As("stranger", "Observability.Reader", "Observability.ContentReader").GetAsync($"/v1/traces/{trace}/content")).StatusCode);
    }

    /// <summary>Trace reads are audited with the viewer (CP-05).</summary>
    [Fact]
    public async Task TraceReads_AreAudited()
    {
        var agent = host.Directory.Add("audited-agent");
        var trace = Otlp.TraceId();
        await host.IngestAsync(Otlp.Request(Otlp.Platform("mcp-gateway", Otlp.Span(trace, "tools/call claims_lookup", Otlp.Tool(agent.Id)))));
        Assert.Equal(HttpStatusCode.OK, (await host.As("ops-1", "Observability.Operator").GetAsync($"/v1/traces/{trace}")).StatusCode);
        var audit = await host.AuditEventAsync(e => e.Operation == "trace.read" && e.TraceId == trace);
        Assert.Equal("ops-1", audit.ActorId);
        Assert.Equal("observability", audit.Source);
    }

    /// <summary>Only operators change thresholds; the change is audited and invalid values refused.</summary>
    [Fact]
    public async Task PackChanges_AreRestrictedAndAudited()
    {
        var sponsor = host.Directory.Person("sponsor-p");
        var agent = host.Directory.Add("pack-agent", sponsor);
        var thresholds = new DriftThresholds { ToolDivergence = 0.3 };
        Assert.Equal(HttpStatusCode.Forbidden, (await host.As("sponsor-p", "Observability.Reader").PutAsJsonAsync($"/v1/agents/{agent.Id}/pack/drift", thresholds)).StatusCode);

        var ops = host.As("ops-2", "Observability.Operator");
        Assert.Equal(HttpStatusCode.BadRequest, (await ops.PutAsJsonAsync($"/v1/agents/{agent.Id}/pack/drift", thresholds with { ToolDivergence = 2 })).StatusCode);
        var pack = (await (await ops.PutAsJsonAsync($"/v1/agents/{agent.Id}/pack/drift", thresholds)).Content.ReadFromJsonAsync<DashboardPack>())!;
        Assert.Equal(0.3, pack.Drift.ToolDivergence);
        Assert.Equal("ops-2", pack.UpdatedBy);
        await host.AuditEventAsync(e => e.Operation == "pack.change" && e.AgentId == agent.Id && e.ActorId == "ops-2");
    }
}
