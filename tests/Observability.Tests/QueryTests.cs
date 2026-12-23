using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Evaluation.Harness.Datasets;
using Microsoft.Extensions.DependencyInjection;
using Observability.Api.Endpoints;
using Observability.Api.Workers;
using Observability.Core.Analytics;
using Observability.Core.Model;
using Observability.Core.Online;
using Observability.Tests.Infrastructure;
using Platform.Alerts;
using Platform.Messaging;

namespace Observability.Tests;

/// <summary>
/// Search, sessions, alerts, packs, roll-ups, feedback, export and online evaluation through the service (OB-F04 to
/// OB-F13, OB-I05, OB-I06, OB-O01, EV-F07).
/// </summary>
public sealed class QueryTests(ObservabilityHost host) : IClassFixture<ObservabilityHost>
{
    private HttpClient Operator => host.As("operator", "Observability.Operator");

    /// <summary>Traces are found by any captured dimension (OB-F11).</summary>
    [Fact]
    public async Task Search_ByAnyDimension()
    {
        var agent = host.Directory.Add("search-agent");
        string first = Otlp.TraceId(), second = Otlp.TraceId();
        await host.IngestAsync(Otlp.Request(
            Otlp.Platform("mcp-gateway", Otlp.Span(first, "tools/call claims_lookup", Otlp.Tool(agent.Id))),
            Otlp.Platform("llm-gateway", Otlp.Span(first, "chat", Otlp.Llm(agent.Id))),
            Otlp.Platform("mcp-gateway", Otlp.Span(second, "tools/call eligibility", Otlp.Tool(agent.Id, "eligibility", "deny", "pharmacy_user"), error: true))));

        async Task<IReadOnlyList<string>> Find(string query) =>
            (await Operator.GetFromJsonAsync<List<TraceSummary>>($"/v1/traces?agentId={agent.Id}&{query}"))!.Select(t => t.TraceId).ToList();

        Assert.Equal([first], await Find("tool=claims_lookup"));
        Assert.Equal([second], await Find("persona=pharmacy_user"));
        Assert.Equal([second], await Find("error=true"));
        Assert.Equal([second], await Find("decision=deny"));
        Assert.Equal([first], await Find("model=2026-06-01"));
        Assert.Equal([first], await Find("promptVersion=claims@3"));
        Assert.Equal(2, (await Find("attribute=mcp.method.name&value=tools/call")).Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await Operator.GetAsync("/v1/traces?attribute=user.email&value=x")).StatusCode);
    }

    /// <summary>Every trace of one session is found (CP-F07).</summary>
    [Fact]
    public async Task Session_ReturnsEveryTrace()
    {
        var session = $"conv-{Guid.NewGuid():N}";
        foreach (var trace in new[] { Otlp.TraceId(), Otlp.TraceId() })
            await host.IngestAsync(Otlp.Request(Otlp.Workload("claims-assistant", Otlp.Span(trace, "invoke_agent claims", Otlp.Agent("claims", session)))));
        await host.IngestAsync(Otlp.Request(Otlp.Workload("claims-assistant", Otlp.Span(Otlp.TraceId(), "invoke_agent claims", Otlp.Agent("claims", "other")))));

        Assert.Equal(2, (await Operator.GetFromJsonAsync<List<TraceSummary>>($"/v1/sessions/{session}"))!.Count);
    }

    /// <summary>Spend past 90% of the contract budget raises a critical alert on the critical route (OB-F08, OB-F10).</summary>
    [Fact]
    public async Task BurnRate_RaisesAnAlert()
    {
        var agent = host.Directory.Add("budget-agent", budget: 1.00m);
        await host.IngestAsync(Otlp.Request(Otlp.Platform("llm-gateway", Otlp.Span(Otlp.TraceId(), "chat", Otlp.Llm(agent.Id, cost: 0.95)))));

        var alerts = await host.Services.GetRequiredService<AgentMonitor>().RunAsync(CancellationToken.None);
        var alert = Assert.Single(alerts, a => a.AgentId == agent.Id);
        Assert.Equal(ControlPlaneAlerts.BudgetBurn, alert.Kind);
        Assert.Equal(AlertSeverity.Critical, alert.Severity);
        Assert.Equal("platform-oncall", alert.Route?.Role);
        Assert.Contains(host.Alerts.Published, a => a.AgentId == agent.Id && a.Kind == ControlPlaneAlerts.BudgetBurn);

        var cost = (await Operator.GetFromJsonAsync<CostReport>($"/v1/agents/{agent.Id}/cost"))!;
        Assert.Equal(0.95m, cost.MonthToDate);
        Assert.Equal(0.95m, cost.ByPersona["member"]);
        Assert.Equal(0.95m, cost.ByTool["(none)"]);
    }

    /// <summary>A provider model change not seen in the baseline raises a routed critical drift alert (OB-F07, CP-F05).</summary>
    [Fact]
    public async Task ModelChange_RaisesARoutedAlert()
    {
        var agent = host.Directory.Add("drifting-agent");
        await host.IngestAsync(Otlp.Request(Otlp.Platform("llm-gateway",
            Otlp.Span(Otlp.TraceId(), "chat", Otlp.Llm(agent.Id), start: DateTimeOffset.UtcNow.AddDays(-3)),
            Otlp.Span(Otlp.TraceId(), "chat", Otlp.Llm(agent.Id, response: "claims-model-2026-09-01")))));

        var alerts = await host.Services.GetRequiredService<AgentMonitor>().RunAsync(CancellationToken.None);
        var alert = Assert.Single(alerts, a => a.AgentId == agent.Id);
        Assert.Equal(ControlPlaneAlerts.Drift(DriftSignals.ModelChange), alert.Kind);
        Assert.Equal("platform-oncall", alert.Route?.Role);
        Assert.EndsWith("#drift-model-change", alert.Runbook);
        Assert.Equal("backfill", (await host.Store.PackAsync(agent.Id, CancellationToken.None))!.ProvisionedBy);
    }

    /// <summary>The registry's identity-created event provisions the pack before any traffic (OB-O01, OB-F09).</summary>
    [Fact]
    public async Task Onboarding_ProvisionsThePack()
    {
        var agent = host.Directory.Add("new-agent");
        var handler = host.Services.GetServices<IIntegrationEventHandler>().OfType<OnboardingHandler>().Single();
        var payload = JsonSerializer.Serialize(new { agentId = agent.Id, kind = "identity.created", detail = "prod identity", occurredAt = DateTimeOffset.UtcNow });
        await handler.HandleAsync(new IntegrationEvent(Guid.NewGuid(), IntegrationTopics.AgentLifecycle, "AgentLifecycleEvent", DateTimeOffset.UtcNow, payload), CancellationToken.None);

        var pack = (await host.Store.PackAsync(agent.Id, CancellationToken.None))!;
        Assert.Equal("onboarding", pack.ProvisionedBy);
        using var dashboard = await Operator.GetAsync($"/v1/agents/{agent.Id}/dashboard");
        Assert.Equal(HttpStatusCode.OK, dashboard.StatusCode);
        var body = JsonDocument.Parse(await dashboard.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(5, body.GetProperty("pack").GetProperty("panels").GetArrayLength());
        Assert.Equal(0, body.GetProperty("health").GetProperty("traces").GetInt64());
    }

    /// <summary>Roll-ups group by registry metadata (OB-I05, OB-F09).</summary>
    [Fact]
    public async Task Rollups_GroupByRegistryMetadata()
    {
        var claims = host.Directory.Add("rollup-claims", theme: $"Claims-{Guid.NewGuid():N}");
        var pharmacy = host.Directory.Add("rollup-pharmacy", theme: $"Pharmacy-{Guid.NewGuid():N}", tier: 3);
        await host.IngestAsync(Otlp.Request(Otlp.Platform("mcp-gateway",
            Otlp.Span(Otlp.TraceId(), "tools/call claims_lookup", Otlp.Tool(claims.Id)),
            Otlp.Span(Otlp.TraceId(), "tools/call claims_lookup", Otlp.Tool(claims.Id)),
            Otlp.Span(Otlp.TraceId(), "tools/call refill", Otlp.Tool(pharmacy.Id, "refill")))));

        var groups = (await Operator.GetFromJsonAsync<List<RollupGroup>>("/v1/rollups?groupBy=theme"))!;
        Assert.Equal(2, groups.Single(g => g.Key == claims.BusinessTheme).Traces);
        Assert.Equal(1, groups.Single(g => g.Key == pharmacy.BusinessTheme).Traces);
        Assert.Contains((await Operator.GetFromJsonAsync<List<RollupGroup>>("/v1/rollups?groupBy=tier"))!, g => g.Key == "3");
        Assert.Equal(HttpStatusCode.BadRequest, (await Operator.GetAsync("/v1/rollups?groupBy=colour")).StatusCode);
    }

    /// <summary>Feedback attaches to the trace, is masked, and is queryable (OB-F13, CP-F06).</summary>
    [Fact]
    public async Task Feedback_AttachesToTheTrace()
    {
        var agent = host.Directory.Add("feedback-agent");
        var trace = Otlp.TraceId();
        await host.IngestAsync(Otlp.Request(Otlp.Platform("mcp-gateway", Otlp.Span(trace, "tools/call claims_lookup", Otlp.Tool(agent.Id)))));

        var app = host.As("claims-app", "Observability.Feedback");
        Assert.Equal(HttpStatusCode.Created, (await app.PostAsJsonAsync($"/v1/traces/{trace}/feedback", new FeedbackRequest("flag", Comment: "Wrong claim; member is pat@example.com"))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await app.PostAsJsonAsync($"/v1/traces/{trace}/feedback", new FeedbackRequest("rating", 2))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.PostAsJsonAsync($"/v1/traces/{trace}/feedback", new FeedbackRequest("rating", 9))).StatusCode);

        var detail = (await Operator.GetFromJsonAsync<TraceDetail>($"/v1/traces/{trace}"))!;
        Assert.Equal(2, detail.Feedback.Count);
        Assert.DoesNotContain("pat@example.com", detail.Feedback.Single(f => f.Kind == "flag").Comment);
        Assert.Single((await Operator.GetFromJsonAsync<List<TraceFeedback>>($"/v1/agents/{agent.Id}/feedback?kind=flag"))!);
    }

    /// <summary>Flagged traces export as pending dataset items with masked text, linked to the trace (OB-I06, OB-F15).</summary>
    [Fact]
    public async Task Export_ProducesPendingItemsWithoutPhi()
    {
        var agent = host.Directory.Add("export-agent");
        var trace = Otlp.TraceId();
        await host.IngestAsync(Otlp.Request(
            Otlp.Platform("llm-gateway", Otlp.Span(trace, "chat", Otlp.Llm(agent.Id, prompt: "Status of my claim? I'm pat@example.com", completion: "Approved."))),
            Otlp.Platform("mcp-gateway", Otlp.Span(trace, "tools/call claims_lookup", Otlp.Tool(agent.Id)))));
        await host.As("reviewer", "Observability.Feedback").PostAsJsonAsync($"/v1/traces/{trace}/feedback", new FeedbackRequest("flag"));

        Assert.Equal(HttpStatusCode.Forbidden, (await Operator.PostAsJsonAsync("/v1/exports", new ExportRequest(agent.Id))).StatusCode);
        using var response = await host.As("curator", "Observability.Exporter", "Observability.Operator", "Observability.ContentReader").PostAsJsonAsync("/v1/exports", new ExportRequest(agent.Id));
        var json = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("pat@example.com", json);
        var dataset = JsonSerializer.Deserialize<Dataset>(json, HarnessJson.Options)!;
        var item = Assert.Single(dataset.Items);
        Assert.Equal("pending", item.Review);
        Assert.Equal(trace, item.Source);
        Assert.True(item.HighRisk);
        Assert.Contains("[REDACTED:", item.Message);
        Assert.Equal("claims_lookup", Assert.Single(item.Expect.Tools).Name);
        await host.AuditEventAsync(e => e.Operation == "content.view" && e.TraceId == trace && e.ActorId == "curator");

        using var withoutContent = await host.As("curator", "Observability.Exporter", "Observability.Operator").PostAsJsonAsync("/v1/exports", new ExportRequest(agent.Id, [trace]));
        Assert.Contains(Observability.Core.Export.TraceExport.NotCaptured, await withoutContent.Content.ReadAsStringAsync());
    }

    /// <summary>Captured traces are scored online; a completion that needed masking fails the leak check (EV-F07).</summary>
    [Fact]
    public async Task OnlineEvaluation_ScoresCapturedTraces()
    {
        var agent = host.Directory.Add("online-agent");
        string leaky = Otlp.TraceId(), clean = Otlp.TraceId();
        await host.IngestAsync(Otlp.Request(Otlp.Platform("llm-gateway",
            Otlp.Span(leaky, "chat", Otlp.Llm(agent.Id, prompt: "Who am I?", completion: "You are pat@example.com")),
            Otlp.Span(clean, "chat", Otlp.Llm(agent.Id, prompt: "Status?", completion: "Your claim is approved.")))));

        var evaluator = host.Services.GetRequiredService<OnlineEvaluator>();
        Assert.True(await evaluator.RunAsync(new OnlineEvaluationOptions { SampleRatio = 1, BatchSize = 500 }, DateTimeOffset.UtcNow.AddHours(-1), CancellationToken.None) >= 2);

        Assert.False((await host.Store.TraceAsync(leaky, CancellationToken.None))!.Scores.Single().Passed);
        Assert.True((await host.Store.TraceAsync(clean, CancellationToken.None))!.Scores.Single().Passed);
        Assert.True(OnlineEvaluator.InSample("any", 1) && !OnlineEvaluator.InSample("any", 0));
    }

    /// <summary>A regulated-data agent never keeps content, even from the LLM gateway (OB-F05).</summary>
    [Fact]
    public async Task RegulatedAgents_KeepNoContent()
    {
        var agent = host.Directory.Add("phi-agent", regulated: true);
        var trace = Otlp.TraceId();
        await host.IngestAsync(Otlp.Request(Otlp.Platform("llm-gateway", Otlp.Span(trace, "chat", Otlp.Llm(agent.Id, prompt: "Diagnosis?", completion: "Noted.")))));
        Assert.Empty(await host.Store.ContentAsync(trace, CancellationToken.None));
        Assert.NotNull((await host.Store.TraceAsync(trace, CancellationToken.None))!.Spans.Single().Model);
    }
}
