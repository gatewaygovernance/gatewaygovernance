using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Agent.Sdk.Loop;
using Evaluation.Harness.Scoring;
using Microsoft.Extensions.DependencyInjection;
using Observability.Api.Endpoints;
using Observability.Api.Replay;
using Observability.Core.Replay;
using Observability.Tests.Infrastructure;
using Platform.Audit;

namespace Observability.Tests;

/// <summary>
/// Replay of a trace against another prompt version through the harness, and the comparison view (OB-F15).
/// </summary>
public sealed class ReplayTests(ReplayTests.Fixture fixture) : IClassFixture<ReplayTests.Fixture>
{
    private const string Reader = "Observability.Reader";
    private const string Content = "Observability.ContentReader";
    private const string Replayer = "Observability.Replayer";

    private ObservabilityHost Host => fixture.Host;

    /// <summary>One trace replays on the target as the harness identity, scored, linked both ways, and the comparison opens.</summary>
    [Fact]
    public async Task Replay_RunsTheTraceThroughTheHarnessAndOpensTheComparison()
    {
        var trace = await IngestAsync("sponsor-r");
        var user = Host.As("sponsor-r", Reader, Content, Replayer);

        var targets = (await user.GetFromJsonAsync<List<ReplayTargetView>>($"/v1/agents/{Fixture.AgentId}/replay-targets"))!;
        Assert.Equal([new ReplayTargetView("candidate", "prompt claims@4")], targets);

        using var response = await user.PostAsJsonAsync($"/v1/traces/{trace}/replays", new ReplayRequest("candidate"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var replay = (await response.Content.ReadFromJsonAsync<ReplayRecord>())!;
        Assert.Equal(trace, replay.TraceId);
        Assert.Equal(fixture.Agent.ReplayTraceId, replay.ReplayTraceId);
        Assert.Equal("claims@3", replay.Original.PromptVersion);
        Assert.Equal("claims@4", replay.Replayed.PromptVersion);
        Assert.Equal(["claims_lookup"], replay.Original.Tools);
        Assert.Equal(["claims_lookup"], replay.Replayed.Tools);
        Assert.Contains(replay.Scores, s => s.Dimension == Dimensions.ToolCorrectness && s.Passed);
        Assert.Contains(replay.Scores, s => s.Dimension == Dimensions.PhiLeak && !s.Passed);
        Assert.False(replay.Passed);

        var sent = Assert.Single(fixture.Agent.Requests, r => r.Message.Contains("Status of my claim", StringComparison.Ordinal));
        Assert.StartsWith("/v1/conversations/eval-", sent.Path, StringComparison.Ordinal);
        Assert.Equal("Bearer member-harness-token", sent.Authorization);
        Assert.DoesNotContain("pat@example.com", sent.Message);
        var audit = await Host.AuditEventAsync(e => e.Operation == "trace.replay" && e.TraceId == trace);
        Assert.Equal(AuditDecisions.Allow, audit.Decision);
        Assert.Equal("sponsor-r", audit.ActorId);

        var comparison = (await user.GetFromJsonAsync<ReplayComparison>($"/v1/replays/{replay.Id}"))!;
        Assert.Equal(replay.Id, comparison.Replay.Id);
        Assert.Contains("[REDACTED:", comparison.Content!.Input);
        Assert.Equal("Approved.", comparison.Content.OriginalOutput);
        Assert.Contains("[REDACTED:", comparison.Content.ReplayedOutput);
        Assert.DoesNotContain("pat@example.com", comparison.Content.ReplayedOutput);
        Assert.Equal(replay.Id, Assert.Single((await user.GetFromJsonAsync<List<ReplayRecord>>($"/v1/traces/{trace}/replays"))!).Id);

        var withoutContent = (await Host.As("sponsor-r", Reader).GetFromJsonAsync<ReplayComparison>($"/v1/replays/{replay.Id}"))!;
        Assert.Null(withoutContent.Content);
        Assert.Equal(HttpStatusCode.NotFound, (await Host.As("stranger", Reader).GetAsync($"/v1/replays/{replay.Id}")).StatusCode);
    }

    /// <summary>Replay needs the replay and content roles within scope, and a target configured for the trace's agent.</summary>
    [Fact]
    public async Task Replay_NeedsTheRolesAndATargetForTheAgent()
    {
        var trace = await IngestAsync("sponsor-s");
        async Task<HttpStatusCode> Replay(string target, string subject, params string[] roles)
        {
            using var response = await Host.As(subject, roles).PostAsJsonAsync($"/v1/traces/{trace}/replays", new ReplayRequest(target));
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.Forbidden, await Replay("candidate", "sponsor-s", Reader, Content));
        Assert.Equal(HttpStatusCode.Forbidden, await Replay("candidate", "sponsor-s", Reader, Replayer));
        Assert.Equal(HttpStatusCode.NotFound, await Replay("candidate", "stranger", Reader, Content, Replayer));
        Assert.Equal(HttpStatusCode.BadRequest, await Replay("nowhere", "sponsor-s", Reader, Content, Replayer));
        Assert.Equal(HttpStatusCode.BadRequest, await Replay("other-agent", "sponsor-s", Reader, Content, Replayer));
    }

    /// <summary>A trace without captured content (a regulated-data agent's, for one) cannot replay, and the refusal is audited.</summary>
    [Fact]
    public async Task Replay_RefusesATraceWithoutCapturedContent()
    {
        var trace = await IngestAsync("sponsor-t", prompt: null);
        using var response = await Host.As("sponsor-t", Reader, Content, Replayer).PostAsJsonAsync($"/v1/traces/{trace}/replays", new ReplayRequest("candidate"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var audit = await Host.AuditEventAsync(e => e.Operation == "trace.replay" && e.TraceId == trace);
        Assert.Equal(AuditDecisions.Deny, audit.Decision);
        Assert.Equal("no_captured_content", audit.Reason);
    }

    /// <summary>Each caller may start only so many replays an hour.</summary>
    [Fact]
    public async Task Replay_IsRateLimitedPerCaller()
    {
        var trace = await IngestAsync("sponsor-u", prompt: null);
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i <= Fixture.MaxPerHour; i++)
        {
            using var response = await Host.As("busy-operator", "Observability.Operator", Content, Replayer).PostAsJsonAsync($"/v1/traces/{trace}/replays", new ReplayRequest("candidate"));
            statuses.Add(response.StatusCode);
        }

        Assert.All(statuses[..Fixture.MaxPerHour], s => Assert.Equal(HttpStatusCode.Conflict, s));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
    }

    /// <summary>A target must be a complete HTTPS deployment.</summary>
    [Fact]
    public void Targets_MustBeHttpsAndComplete()
    {
        static ReplayOptions With(Action<ReplayTarget> change)
        {
            var target = new ReplayTarget { AgentId = Guid.NewGuid(), BaseUrl = "https://agent.test", Label = "model x", Tokens = { ["member"] = "/run/secrets/member" } };
            change(target);
            return new ReplayOptions { Targets = { ["t"] = target } };
        }

        With(_ => { }).Validate();
        Assert.Throws<InvalidOperationException>(() => With(t => t.BaseUrl = "http://agent.test").Validate());
        Assert.Throws<InvalidOperationException>(() => With(t => t.AgentId = Guid.Empty).Validate());
        Assert.Throws<InvalidOperationException>(() => With(t => t.Label = " ").Validate());
        Assert.Throws<InvalidOperationException>(() => With(t => t.Tokens.Clear()).Validate());
    }

    /// <summary>
    /// A trace of the replay agent, sponsored by the subject, with captured content unless <paramref name="prompt"/> is null.
    /// </summary>
    private async Task<string> IngestAsync(string sponsor, string? prompt = "Status of my claim? I'm pat@example.com")
    {
        Host.Directory.Add("replay-agent", Host.Directory.Person(sponsor), id: Fixture.AgentId);
        var trace = Otlp.TraceId();
        await Host.IngestAsync(Otlp.Request(
            Otlp.Platform("llm-gateway", Otlp.Span(trace, "chat", Otlp.Llm(Fixture.AgentId, prompt: prompt, completion: prompt is null ? null : "Approved."))),
            Otlp.Platform("mcp-gateway", Otlp.Span(trace, "tools/call claims_lookup", Otlp.Tool(Fixture.AgentId)))));
        return trace;
    }

    /// <summary>
    /// The control plane with two replay targets (one for another agent) whose deployment is a stub agent.
    /// </summary>
    public sealed class Fixture : IDisposable
    {
        public const int MaxPerHour = 3;

        public static readonly Guid AgentId = Guid.NewGuid();

        private readonly string _tokens = Path.Combine(Path.GetTempPath(), $"replay-{Guid.NewGuid():N}");

        public Fixture()
        {
            Directory.CreateDirectory(_tokens);
            var token = Path.Combine(_tokens, "member");
            File.WriteAllText(token, "member-harness-token\n");
            Host = new ObservabilityHost(
                new Dictionary<string, string?>
                {
                    ["Observability:Replay:MaxPerHour"] = MaxPerHour.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["Observability:Replay:Targets:candidate:AgentId"] = AgentId.ToString(),
                    ["Observability:Replay:Targets:candidate:BaseUrl"] = "https://candidate.agents.test",
                    ["Observability:Replay:Targets:candidate:Label"] = "prompt claims@4",
                    ["Observability:Replay:Targets:candidate:Tokens:member"] = token,
                    ["Observability:Replay:Targets:other-agent:AgentId"] = Guid.NewGuid().ToString(),
                    ["Observability:Replay:Targets:other-agent:BaseUrl"] = "https://other.agents.test",
                    ["Observability:Replay:Targets:other-agent:Label"] = "model y",
                    ["Observability:Replay:Targets:other-agent:Tokens:member"] = token,
                },
                services => services.AddHttpClient(TraceReplayer.ClientName("candidate")).ConfigurePrimaryHttpMessageHandler(() => new StubAgentHandler(Agent)));
        }

        public ObservabilityHost Host { get; }

        public StubAgent Agent { get; } = new();

        public void Dispose()
        {
            Host.Dispose();
            Directory.Delete(_tokens, recursive: true);
        }
    }

    /// <summary>
    /// What the stub agent was asked, and the turn it answers: the new prompt version, the same tool, and an answer that
    /// leaks an e-mail address.
    /// </summary>
    public sealed class StubAgent
    {
        public string ReplayTraceId { get; } = Otlp.TraceId();

        public ConcurrentQueue<(string Path, string? Authorization, string Message)> Requests { get; } = new();

        public TurnResult Turn => new(
            "eval", TurnStatuses.Completed, Answer: "Approved, we emailed pat@example.com.", PromptVersion: "claims@4", TraceId: ReplayTraceId,
            Model: "claims-model-2026-07-01", Tokens: 120, Trajectory: [new TrajectoryStep("tool", "claims_lookup")]);
    }

    /// <summary>
    /// Answers every turn as the stub agent.
    /// </summary>
    private sealed class StubAgentHandler(StubAgent agent) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement;
            agent.Requests.Enqueue((request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString(), body.GetProperty("message").GetString()!));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(agent.Turn, options: JsonSerializerOptions.Web) };
        }
    }
}
