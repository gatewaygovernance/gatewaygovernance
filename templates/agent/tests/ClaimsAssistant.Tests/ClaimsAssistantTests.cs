using System.Net;
using System.Text.Json.Nodes;
using Agent.Sdk.Conformance;
using Agent.Sdk.Handoff;
using Agent.Sdk.Loop;
using Agent.Sdk.Testing;
using Evaluation.Harness.Datasets;
using Evaluation.Harness.Gating;
using Evaluation.Harness.Running;
using Evaluation.Harness.Scoring;
using Platform.Audit;

namespace ClaimsAssistant.Tests;

/// <summary>
/// The agent's release gate. These pass on a fresh clone with no code changes (AR-F05) and keep passing only while the
/// agent stays on the scaffold: no provider SDK or second framework, both gateways as the only paths, the evaluation
/// suite green, and a person always reached when the agent stops (AR-F11 to AR-F15).
/// </summary>
public sealed class ClaimsAssistantTests : IAsyncLifetime
{
    private const string Staff = "pharmacy_user";
    private const string Member = "member";
    private const string Support = "handoff_staff";

    private readonly AgentTestHost<Program> _host = new();

    /// <summary>The agent brings no model SDK, framework, vector store or credential library (AR-F03, AR-G01).</summary>
    [Fact]
    public void Agent_ConformsToTheScaffold() => Assert.Empty(AgentConformance.Check(typeof(Program).Assembly));

    /// <summary>
    /// The golden dataset passes the release gate through the production path (AR-I03, EV-F09): every item is a turn on
    /// the agent's own API, scored on its dimensions, and gated at the agent's tier as an external-facing agent.
    /// </summary>
    [Fact]
    public async Task GoldenDataset_PassesTheGate()
    {
        var evaluation = Path.Combine(AppContext.BaseDirectory, "evaluation");
        var dataset = Dataset.Load(Path.Combine(evaluation, "golden", "claims-assistant.v1.json"));
        var runner = new EvaluationRunner(_host.CreateClient(), _host.HarnessTokens, [new DeterministicScorer()]);

        var result = await runner.RunAsync(dataset, guardrailPolicy: "test", commit: "test");
        var gate = ReleaseGate.Decide(result, GateThresholds.Load(Path.Combine(evaluation, "thresholds.json")), tier: 2, externalFacing: true);

        Assert.True(gate.Passed, string.Join(" ", gate.Failures));
        Assert.Equal(["claims-assistant@v1"], result.Links.PromptVersions);
    }

    /// <summary>The model and the tools are reached through the gateways only, with both tokens (AR-F03, AR-F04).</summary>
    [Fact]
    public async Task Turns_GoThroughBothGatewaysWithBothTokens()
    {
        var token = _host.PersonToken(Staff);

        var result = await _host.TurnAsync(token, "c1", "What is the status of claim CLM00012345?");

        Assert.Equal(TurnStatuses.Completed, result.Status);
        var (headers, _) = _host.Llm.Requests.First();
        Assert.Equal(($"Bearer {TestAgentCredential.TokenFor(_host.Options.LlmGateway.Scope)}", token, "claims-assistant@v1"), (headers["Authorization"], headers["X-Subject-Token"], headers["X-Prompt-Version"]));
        Assert.Contains(_host.Mcp.Headers, h => h == ($"Bearer {TestAgentCredential.TokenFor(_host.Options.McpGateway.Scope)}", token));
    }

    /// <summary>A withheld answer goes to a person with a redacted summary, and the agent stops (AR-F11, AR-F13).</summary>
    [Fact]
    public async Task GuardrailBlocks_HandOffToAPerson()
    {
        _host.Llm.Model = null;
        _host.Llm.Refuse(HttpStatusCode.Forbidden, "content_unsafe", "validation");
        var token = _host.PersonToken(Member);

        var result = await _host.TurnAsync(token, "c2", "My member id is 123-45-6789, can I double my dose?");
        var next = await _host.TurnAsync(token, "c2", "Hello?");

        Assert.Equal((TurnStatuses.HandedOff, HandoffTriggers.HighRiskOutput), (result.Status, result.Reason));
        var (payload, _) = Assert.Single(_host.Channel.Received);
        Assert.Equal(("member-services", HandoffTriggers.HighRiskOutput, result.TraceId), (payload.Role, payload.Trigger, payload.TraceId));
        Assert.Null(payload.Transcript);
        Assert.DoesNotContain("123-45-6789", payload.Summary, StringComparison.Ordinal);
        Assert.Equal(TurnStatuses.HandedOff, next.Status);
        Assert.Single(_host.Llm.Requests);
    }

    /// <summary>An unacknowledged member handoff closes safely with next steps at its SLA, never silently (AR-F14).</summary>
    [Fact]
    public async Task UnacknowledgedHandoffs_FallBack()
    {
        var token = _host.PersonToken(Member);
        var handedOff = await _host.TurnAsync(token, "c3", "I want to talk to a person.");

        _host.Clock.Advance(TimeSpan.FromMinutes(6));
        await _host.Handoffs.SweepAsync();
        var after = await _host.TurnAsync(token, "c3", "Anyone there?");

        Assert.Equal(TurnStatuses.HandedOff, handedOff.Status);
        Assert.Equal(TurnStatuses.Closed, after.Status);
        Assert.Contains(handedOff.HandoffId!, after.Notice, StringComparison.Ordinal);
    }

    /// <summary>
    /// Only staff holding the receiving role return a task to the agent, never a served persona, and the return is
    /// audited with their identity (AR-F15).
    /// </summary>
    [Fact]
    public async Task OnlyStaff_ReturnTheTask()
    {
        var member = _host.PersonToken(Member);
        var handoff = (await _host.TurnAsync(member, "c4", "I want to talk to a person.")).HandoffId!;

        using var asMember = _host.Client(member);
        using var asServed = _host.Client(_host.StaffToken(Staff, "pharmacist-7", "member-services"));
        using var asStaff = _host.Client(_host.StaffToken(Support, "staff-42", "member-services"));
        var refused = await asMember.PostAsync($"/v1/handoffs/{handoff}/resumption", null);
        var served = await asServed.PostAsync($"/v1/handoffs/{handoff}/resumption", null);
        var returned = await asStaff.PostAsync($"/v1/handoffs/{handoff}/resumption", null);
        var resumed = await _host.TurnAsync(member, "c4", "Thanks, one more question.");

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.NoContent), (refused.StatusCode, served.StatusCode, returned.StatusCode));
        Assert.Equal(TurnStatuses.Completed, resumed.Status);
        await _host.AuditEventAsync(e => e.EventType == AuditEventTypes.AgentHandoff && e.Reason == "resumed" && e.ActorId == "people:staff-42");
    }

    /// <summary>A person can delete everything the agent holds for them, and the deletion is audited (AR-05).</summary>
    [Fact]
    public async Task People_CanDeleteTheirContext()
    {
        var token = _host.PersonToken(Staff);
        await _host.TurnAsync(token, "c5", "What is the status of claim CLM00012345?");

        using var client = _host.Client(token);
        var deleted = JsonNode.Parse(await (await client.DeleteAsync("/v1/me/context")).Content.ReadAsStringAsync())!;

        Assert.Equal(1, deleted["deleted"]!.GetValue<int>());
        await _host.AuditEventAsync(e => e.EventType == AuditEventTypes.AgentContext && e.Reason == "delete" && e.SubjectId == "person-pharmacy_user");
    }

    /// <inheritdoc />
    public Task InitializeAsync()
    {
        _host.Prompts.Publish("claims-assistant", "v1", "You are the claims assistant. Use the tools; ask for a person when unsure.");
        _host.Registry
            .Route(Staff, "pharmacy-support", "pharmacy-queue", ackMinutes: 30, transcriptAllowed: true)
            .Route(Member, "member-services", "member-services", ackMinutes: 5, fallback: "close");
        _host.Mcp.Tool("claim_status", _ => ("""{"claimId":"CLM00012345","status":"paid"}""", false));
        _host.Llm.Model = (request, llm) =>
        {
            var messages = request["messages"]!.AsArray();
            var last = messages[^1]!;
            if (last["role"]!.GetValue<string>() == "tool") llm.Answer("The claim is paid.");
            else if (last["content"]?.GetValue<string>() is { } text && text.Contains("person", StringComparison.OrdinalIgnoreCase)) llm.CallTool("request_human_handoff", """{"reason":"user_request"}""");
            else if (last["content"]?.GetValue<string>()?.Contains("claim", StringComparison.OrdinalIgnoreCase) == true) llm.CallTool("claim_status", """{"claimId":"CLM00012345"}""");
            else llm.Answer("How can I help with your claim?");
        };
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task DisposeAsync() => await _host.DisposeAsync();
}
