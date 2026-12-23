using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using LlmGateway.IntegrationTests.Infrastructure;
using LlmGateway.Pipeline.Telemetry;
using Platform.Policy;

namespace LlmGateway.IntegrationTests;

/// <summary>
/// ADR-0017 decision 8: prompts and completions reach the span only when telemetry permits it, every grant allows it
/// and no profile forbids it, and then only redacted with every pack, whatever the inspection mode.
/// </summary>
public sealed class ContentCaptureTests
{
    private const string Key = "mcpk_capture_0123456789";
    private const string FlagOnly = "controls:\n  prompt-inspection:\n    settings: { mode: flag }\n  completion-inspection:\n    settings: { mode: flag }\n";

    /// <summary>With every condition met, redacted content is on the span even though inspection only flagged it.</summary>
    [Fact]
    public async Task Capture_IsRedactedWithEveryPack()
    {
        var (spans, input, output) = await CallAsync([Grant(true), Grant(true)], compliance: null);

        Assert.Contains("[REDACTED:pan]", input, StringComparison.Ordinal);
        Assert.DoesNotContain("4111", input, StringComparison.Ordinal);
        Assert.Contains("[REDACTED:email]", output, StringComparison.Ordinal);
        Assert.NotEmpty(spans);
    }

    /// <summary>One grant without capture, or a profile that forbids it, keeps content off the span.</summary>
    [Fact]
    public async Task Capture_NeedsEveryGrantAndNoForbiddingProfile()
    {
        Assert.Null((await CallAsync([Grant(true), Grant(false)], compliance: null)).Input);
        Assert.Null((await CallAsync([Grant(true)], compliance: new ComplianceSettingsDto(["hipaa"], [], [], 6, true, ContentCaptureForbidden: true))).Input);
    }

    /// <summary>
    /// OB-F02: the span carries sampling parameters, the declared prompt version, cost and the fallback flag, and the
    /// audit event the prompt version; a prompt version that is not a short identifier is refused.
    /// </summary>
    [Fact]
    public async Task LlmSpan_CarriesCallMetadata()
    {
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == LlmTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => spans.Enqueue(activity),
        };
        ActivitySource.AddActivityListener(listener);
        using var gateway = new LlmGatewayFactory();
        var agent = LlmTestAgents.Agent($"spn-span-{Guid.NewGuid():N}");
        gateway.Registry.Register(agent, [LlmTestAgents.ChatModel], Key);
        var body = LlmTestAgents.Chat();
        body["temperature"] = 0.2;
        body["max_tokens"] = 64;

        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions") { Content = System.Net.Http.Json.JsonContent.Create(body) };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Key);
        request.Headers.Add("X-Prompt-Version", "claims-summary@3");
        Assert.Equal(HttpStatusCode.OK, (await gateway.CreateClient().SendAsync(request)).StatusCode);

        var span = spans.Last(s => (string?)s.GetTagItem("llm_gateway.agent.id") == agent.AgentId.ToString());
        Assert.Equal(0.2, span.GetTagItem("gen_ai.request.temperature"));
        Assert.Equal(64, span.GetTagItem("gen_ai.request.max_tokens"));
        Assert.Equal("claims-summary@3", span.GetTagItem("llm_gateway.prompt.version"));
        Assert.Equal(false, span.GetTagItem("llm_gateway.fallback"));
        Assert.Equal("claims-summary@3", (await gateway.AuditEventAsync(e => e.AgentId == agent.AgentId)).PromptVersion);

        var bad = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions") { Content = System.Net.Http.Json.JsonContent.Create(LlmTestAgents.Chat()) };
        bad.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Key);
        bad.Headers.Add("X-Prompt-Version", "patient John Smith 1970-01-01");
        Assert.Equal(HttpStatusCode.BadRequest, (await gateway.CreateClient().SendAsync(bad)).StatusCode);
    }

    /// <summary>
    /// Runs one call with capture permitted and returns the span's captured attributes.
    /// </summary>
    private static async Task<(IReadOnlyList<Activity> Spans, string? Input, string? Output)> CallAsync(IReadOnlyList<PolicyGrantDto> grants, ComplianceSettingsDto? compliance)
    {
        var principal = $"spn-capture-{Guid.NewGuid():N}";
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == LlmTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => spans.Enqueue(activity),
        };
        ActivitySource.AddActivityListener(listener);

        using var gateway = new LlmGatewayFactory(new Dictionary<string, string?> { ["Telemetry:ContentCapture"] = "permitted" }, FlagOnly);
        var agent = LlmTestAgents.Agent(principal) with { Grants = grants, Compliance = compliance };
        gateway.Registry.Register(agent, [LlmTestAgents.ChatModel], Key);
        gateway.Models.Reply = "Write to member@example.test about it.";

        var response = await gateway.CreateClient().SendAsync("/v1/chat/completions", Key, LlmTestAgents.Chat(content: "Refund card 4111 1111 1111 1111."));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var span = spans.LastOrDefault(s => (string?)s.GetTagItem("llm_gateway.agent.id") == agent.AgentId.ToString());
        Assert.NotNull(span);
        return ([.. spans], (string?)span.GetTagItem("gen_ai.input.messages"), (string?)span.GetTagItem("gen_ai.output.messages"));
    }

    /// <summary>
    /// A grant with or without capture.
    /// </summary>
    private static PolicyGrantDto Grant(bool capture) => new("system", "claims-mcp", $"tool-{Guid.NewGuid():N}", [], null, CaptureContent: capture);
}
