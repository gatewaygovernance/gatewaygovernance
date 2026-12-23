using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Observability.Core.Model;
using Observability.Core.Packs;
using Observability.Core.Replay;
using Observability.Core.Storage;
using Observability.Tests.Infrastructure;
using TraceFilter = Observability.Core.Model.TraceFilter;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Observability.Tests;

/// <summary>
/// OTLP ingestion end to end (OB-I01, CP-I01, OB-N01, OB-N02).
/// </summary>
public sealed class IngestionTests(ObservabilityHost host) : IClassFixture<ObservabilityHost>
{
    /// <summary>The OpenTelemetry SDK's own OTLP exporter delivers spans with no platform SDK (OB-I01).</summary>
    [Fact]
    public async Task OtlpExporter_TracesAppear()
    {
        var agent = host.Directory.Add("exporter-agent");
        var client = new HttpClient(new SynchronousHandler { InnerHandler = host.Server.CreateHandler() }) { BaseAddress = host.Server.BaseAddress };
        client.DefaultRequestHeaders.Authorization = host.As(ObservabilityHost.Collector, "Observability.Ingest").DefaultRequestHeaders.Authorization;
        using var source = new ActivitySource("test.gateway");
        using (var provider = Sdk.CreateTracerProviderBuilder()
                   .SetResourceBuilder(ResourceBuilder.CreateEmpty().AddService("mcp-gateway").AddAttributes([new(SourceTrust.Attribute, SourceTrust.Platform)]))
                   .AddSource(source.Name)
                   .AddOtlpExporter(o =>
                   {
                       o.Protocol = OtlpExportProtocol.HttpProtobuf;
                       o.Endpoint = new Uri("http://localhost/v1/traces");
                       o.HttpClientFactory = () => client;
                       o.ExportProcessorType = ExportProcessorType.Simple;
                   })
                   .Build())
        {
            string traceId;
            using (var activity = source.StartActivity("tools/call claims_lookup")!)
            {
                foreach (var (key, value) in Otlp.Tool(agent.Id)) activity.SetTag(key, value);
                traceId = activity.TraceId.ToString();
            }

            provider.ForceFlush();
            var trace = await host.As("operator", "Observability.Operator").GetFromJsonAsync<TraceDetail>($"/v1/traces/{traceId}");
            var span = trace!.Spans.Single();
            Assert.Equal(SpanKinds.Tool, span.Kind);
            Assert.Equal("claims_lookup", span.Tool);
            Assert.True(trace.Trace.Verified);
            Assert.Equal(agent.Id, trace.Trace.AgentId);
        }
    }

    /// <summary>Gateway, MCP server, guardrail and agent spans share one trace with every kind typed and nested (CP-I01, OB-F01, OB-F12, OB-F14).</summary>
    [Fact]
    public async Task OneTrace_SpansAllSources()
    {
        var agent = host.Directory.Add("claims-assistant");
        var trace = Otlp.TraceId();
        string root = Otlp.SpanId(), chat = Otlp.SpanId(), toolCall = Otlp.SpanId(), gatewayTool = Otlp.SpanId();
        await host.IngestAsync(Otlp.Request(
            Otlp.Workload("claims-assistant",
                Otlp.Span(trace, "invoke_agent claims-assistant", Otlp.Agent("claims-assistant", "conv-all"), spanId: root, ms: 400),
                Otlp.Span(trace, "chat claims-model", new Dictionary<string, object> { ["gen_ai.operation.name"] = "chat" }, root, spanId: chat),
                Otlp.Span(trace, "execute_tool claims_lookup", new Dictionary<string, object> { ["gen_ai.operation.name"] = "execute_tool", ["gen_ai.tool.name"] = "claims_lookup" }, root, spanId: toolCall),
                Otlp.Span(trace, "handoff user_request", new Dictionary<string, object> { ["agent.handoff.trigger"] = "user_request" }, root)),
            Otlp.Platform("llm-gateway", Otlp.Span(trace, "chat", Otlp.Llm(agent.Id), chat)),
            Otlp.Platform("mcp-gateway", Otlp.Span(trace, "tools/call claims_lookup", Otlp.Tool(agent.Id), toolCall, spanId: gatewayTool)),
            Otlp.Platform("guardrail", Otlp.Span(trace, "POST /v1/inspect", new Dictionary<string, object>(), gatewayTool)),
            Otlp.Workload("mcp-server", Otlp.Span(trace, "execute_tool claims_lookup", new Dictionary<string, object> { ["gen_ai.operation.name"] = "execute_tool", ["mcp_server.agent.id"] = agent.Id.ToString() }, gatewayTool)),
            Otlp.Workload("billing-agent", Otlp.Span(trace, "invoke_agent billing", Otlp.Agent("billing-agent", "conv-all"), toolCall))));

        var detail = (await host.As("operator", "Observability.Operator").GetFromJsonAsync<TraceDetail>($"/v1/traces/{trace}"))!;
        Assert.Superset(new HashSet<string> { SpanKinds.Agent, SpanKinds.Llm, SpanKinds.Tool, SpanKinds.Guardrail, SpanKinds.HumanHandoff }, detail.Spans.Select(s => s.Kind).ToHashSet());
        Assert.Superset(new HashSet<string> { "llm-gateway", "mcp-gateway", "mcp-server", "claims-assistant" }, detail.Spans.Select(s => s.Service).ToHashSet());
        Assert.Equal("user_request", detail.Spans.Single(s => s.Kind == SpanKinds.HumanHandoff).HandoffTrigger);
        var handoff = Assert.Single(detail.AgentHandoffs);
        Assert.Equal(("claims-assistant", "billing-agent"), (handoff.FromAgent, handoff.ToAgent));
        Assert.True(detail.Trace.Verified);
        Assert.Equal(agent.Id, detail.Trace.AgentId);
        Assert.Equal("conv-all", detail.Trace.SessionId);
    }

    /// <summary>OTLP JSON, gzip-compressed as collectors send it, is accepted with hex ids.</summary>
    [Fact]
    public async Task JsonEncoding_IsAccepted()
    {
        var trace = Otlp.TraceId();
        var start = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000;
        var json = $$$"""
            {"resourceSpans":[{"resource":{"attributes":[{"key":"service.name","value":{"stringValue":"plain-collector"}}]},
             "scopeSpans":[{"spans":[{"traceId":"{{{trace}}}","spanId":"{{{Otlp.SpanId()}}}","name":"chat","kind":3,
               "startTimeUnixNano":"{{{start}}}","endTimeUnixNano":"{{{start + 5_000_000}}}",
               "attributes":[{"key":"gen_ai.operation.name","value":{"stringValue":"chat"}},{"key":"gen_ai.usage.output_tokens","value":{"intValue":"12"}}]}]}]}]}
            """;
        using var compressed = new MemoryStream();
        await using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true)) await gzip.WriteAsync(Encoding.UTF8.GetBytes(json));
        var content = new ByteArrayContent(compressed.ToArray());
        content.Headers.ContentType = new("application/json");
        content.Headers.ContentEncoding.Add("gzip");

        using var response = await host.As(ObservabilityHost.Collector, "Observability.Ingest").PostAsync("/v1/traces", content);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        var detail = (await host.Store.TraceAsync(trace, CancellationToken.None))!;
        var span = detail.Spans.Single();
        Assert.Equal(12, span.OutputTokens);
        Assert.Equal(SourceTrust.Workload, span.Trust);
    }

    /// <summary>A retried export does not duplicate spans.</summary>
    [Fact]
    public async Task Retries_AreIdempotent()
    {
        var agent = host.Directory.Add("retry-agent");
        var trace = Otlp.TraceId();
        var request = Otlp.Request(Otlp.Platform("mcp-gateway", Otlp.Span(trace, "tools/call claims_lookup", Otlp.Tool(agent.Id)), Otlp.Span(trace, "tools/call eligibility", Otlp.Tool(agent.Id, "eligibility"))));
        await host.IngestAsync(request);
        await host.IngestAsync(request);
        Assert.Equal(2, (await host.Store.TraceAsync(trace, CancellationToken.None))!.Spans.Count);
    }

    /// <summary>A span is queryable as soon as its export is acknowledged (OB-N01), and partial rejects are reported.</summary>
    [Fact]
    public async Task Spans_AreQueryableOnAcknowledgement()
    {
        var trace = Otlp.TraceId();
        var bad = Otlp.Span(trace, "bad", new Dictionary<string, object>());
        bad.SpanId = Google.Protobuf.ByteString.CopyFrom(new byte[3]);
        using var response = await host.As(ObservabilityHost.Collector, "Observability.Ingest")
            .PostAsync("/v1/traces", Otlp.Protobuf(Otlp.Request(Otlp.Platform("mcp-gateway", bad, Otlp.Span(trace, "good", new Dictionary<string, object>())))));
        response.EnsureSuccessStatusCode();
        var reply = OpenTelemetry.Proto.Collector.Trace.V1.ExportTraceServiceResponse.Parser.ParseFrom(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(1, reply.PartialSuccess.RejectedSpans);
        Assert.NotNull(await host.Store.TraceAsync(trace, CancellationToken.None));
    }

    /// <summary>Only exporters with an ingest role may send spans.</summary>
    [Fact]
    public async Task Ingest_NeedsTheIngestRole()
    {
        var request = Otlp.Protobuf(Otlp.Request(Otlp.Platform("mcp-gateway", Otlp.Span(Otlp.TraceId(), "x", new Dictionary<string, object>()))));
        Assert.Equal(HttpStatusCode.Forbidden, (await host.As("reader", "Observability.Reader").PostAsync("/v1/traces", request)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateClient().PostAsync("/v1/traces", request)).StatusCode);
    }

    /// <summary>Beyond the concurrent-write limit the service answers 503 with Retry-After, and the held export completes (OB-N02).</summary>
    [Fact]
    public async Task Saturation_ReturnsRetryableBackPressure()
    {
        var gate = new BlockingGate();
        using var saturated = new ObservabilityHost(new() { ["Observability:MaxConcurrentWrites"] = "1" }, services =>
        {
            var inner = services.Single(d => d.ServiceType == typeof(IObservabilityStore));
            services.Remove(inner);
            services.AddSingleton<IObservabilityStore>(p => new BlockingStore((IObservabilityStore)inner.ImplementationFactory!(p), gate));
        });
        var collector = saturated.As(ObservabilityHost.Collector, "Observability.Ingest");
        var first = collector.PostAsync("/v1/traces", Otlp.Protobuf(Otlp.Request(Otlp.Platform("mcp-gateway", Otlp.Span(Otlp.TraceId(), "a", new Dictionary<string, object>())))));
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        using var second = await collector.PostAsync("/v1/traces", Otlp.Protobuf(Otlp.Request(Otlp.Platform("mcp-gateway", Otlp.Span(Otlp.TraceId(), "b", new Dictionary<string, object>())))));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, second.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), second.Headers.RetryAfter?.Delta);

        gate.Release.SetResult();
        Assert.Equal(HttpStatusCode.OK, (await first).StatusCode);
    }

    /// <summary>
    /// Lets the OTLP exporter's synchronous send reach the in-process test server, which only serves asynchronously.
    /// </summary>
    private sealed class SynchronousHandler : DelegatingHandler
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            SendAsync(request, cancellationToken).GetAwaiter().GetResult();
    }

    /// <summary>Signals when the first write enters and lets it continue when released.</summary>
    private sealed class BlockingGate
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>A store whose writes wait on a gate.</summary>
    private sealed class BlockingStore(IObservabilityStore inner, BlockingGate gate) : IObservabilityStore
    {
        public async Task WriteAsync(IReadOnlyList<SpanRecord> spans, CancellationToken cancellationToken)
        {
            gate.Entered.TrySetResult();
            await gate.Release.Task;
            await inner.WriteAsync(spans, cancellationToken);
        }

        public Task InitializeAsync(CancellationToken cancellationToken) => inner.InitializeAsync(cancellationToken);

        public Task<TraceDetail?> TraceAsync(string traceId, CancellationToken cancellationToken) => inner.TraceAsync(traceId, cancellationToken);

        public Task<IReadOnlyList<SpanContentView>> ContentAsync(string traceId, CancellationToken cancellationToken) => inner.ContentAsync(traceId, cancellationToken);

        public Task<IReadOnlyList<TraceSummary>> SearchAsync(TraceFilter filter, CancellationToken cancellationToken) => inner.SearchAsync(filter, cancellationToken);

        public Task<SignalCounts> SignalsAsync(Guid agentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) => inner.SignalsAsync(agentId, from, to, cancellationToken);

        public Task<WindowProfile> ProfileAsync(Guid agentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) => inner.ProfileAsync(agentId, from, to, cancellationToken);

        public Task<CostData> CostAsync(Guid agentId, DateTimeOffset now, CancellationToken cancellationToken) => inner.CostAsync(agentId, now, cancellationToken);

        public Task<IReadOnlyList<AgentTotals>> TotalsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) => inner.TotalsAsync(from, to, cancellationToken);

        public Task AddFeedbackAsync(TraceFeedback feedback, CancellationToken cancellationToken) => inner.AddFeedbackAsync(feedback, cancellationToken);

        public Task<IReadOnlyList<TraceFeedback>> FeedbackAsync(Guid agentId, string? kind, DateTimeOffset since, CancellationToken cancellationToken) => inner.FeedbackAsync(agentId, kind, since, cancellationToken);

        public Task<DashboardPack?> PackAsync(Guid agentId, CancellationToken cancellationToken) => inner.PackAsync(agentId, cancellationToken);

        public Task<IReadOnlyList<DashboardPack>> PacksAsync(CancellationToken cancellationToken) => inner.PacksAsync(cancellationToken);

        public Task<bool> SavePackAsync(DashboardPack pack, bool onlyIfMissing, CancellationToken cancellationToken) => inner.SavePackAsync(pack, onlyIfMissing, cancellationToken);

        public Task<IReadOnlyList<CapturedTrace>> UnscoredAsync(DateTimeOffset since, int limit, CancellationToken cancellationToken) => inner.UnscoredAsync(since, limit, cancellationToken);

        public Task AddScoresAsync(IReadOnlyList<OnlineScore> scores, CancellationToken cancellationToken) => inner.AddScoresAsync(scores, cancellationToken);

        public Task AddReplayAsync(ReplayRecord replay, string? answer, DateTimeOffset answerExpiresAt, CancellationToken cancellationToken) => inner.AddReplayAsync(replay, answer, answerExpiresAt, cancellationToken);

        public Task<ReplayRecord?> ReplayAsync(Guid replayId, CancellationToken cancellationToken) => inner.ReplayAsync(replayId, cancellationToken);

        public Task<IReadOnlyList<ReplayRecord>> ReplaysAsync(string traceId, CancellationToken cancellationToken) => inner.ReplaysAsync(traceId, cancellationToken);

        public Task<string?> ReplayAnswerAsync(Guid replayId, CancellationToken cancellationToken) => inner.ReplayAnswerAsync(replayId, cancellationToken);

        public Task<PurgeResult> PurgeAsync(DateTimeOffset now, CancellationToken cancellationToken) => inner.PurgeAsync(now, cancellationToken);

        public Task<IReadOnlyList<AgentStorage>> StorageAsync(CancellationToken cancellationToken) => inner.StorageAsync(cancellationToken);
    }
}
