using System.Net;
using Agent.Sdk.Handoff;
using Agent.Sdk.Loop;
using Agent.Sdk.Tests.Infrastructure;

namespace Agent.Sdk.Tests;

/// <summary>
/// AR-F07, AR-F04, AR-F11, AR-N03: the loop is bounded and every stop is a structured result and a handoff; refusals
/// from both gateways are handled by class; streaming passes text through as the gateway releases it.
/// </summary>
public sealed class LoopTests : IAsyncLifetime
{
    private readonly ReferenceAgent _agent = new();

    /// <summary>More tool rounds than allowed stop the turn and hand it to a person.</summary>
    [Fact]
    public async Task ToolIterations_AreBounded()
    {
        _agent.Settings["Agent:Bounds:MaxToolIterations"] = "1";
        _agent.Llm.CallTool(ReferenceAgent.Tool).CallTool(ReferenceAgent.Tool);

        var result = await TurnAsync(ReferenceAgent.Staff);

        Assert.Equal((TurnStatuses.HandedOff, "max_tool_iterations"), (result.Status, result.Reason));
        Assert.Equal(HandoffTriggers.BoundedStop, Assert.Single(_agent.Channel.Received).Payload.Trigger);
    }

    /// <summary>A turn that reaches its token budget stops before the next model call.</summary>
    [Fact]
    public async Task Tokens_AreBounded()
    {
        _agent.Settings["Agent:Bounds:MaxTokens"] = "100";
        _agent.Llm.CallTool(ReferenceAgent.Tool).Answer("never reached");

        var result = await TurnAsync(ReferenceAgent.Staff);

        Assert.Equal((TurnStatuses.HandedOff, "max_tokens"), (result.Status, result.Reason));
        Assert.Single(_agent.Llm.Requests);
    }

    /// <summary>A turn past its time limit stops and hands off.</summary>
    [Fact]
    public async Task Time_IsBounded()
    {
        _agent.Settings["Agent:Bounds:Timeout"] = "00:00:01";
        _agent.Mcp.Tool("slow_tool", _ =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(3));
            return ("late", false);
        });
        _agent.Llm.CallTool("slow_tool");

        var result = await TurnAsync(ReferenceAgent.Staff);

        Assert.Equal((TurnStatuses.HandedOff, "timeout"), (result.Status, result.Reason));
    }

    /// <summary>Consecutive tool failures hand the task to a person.</summary>
    [Fact]
    public async Task RepeatedToolFailures_HandOff()
    {
        _agent.Mcp.Tool("broken_tool", _ => ("upstream down", true));
        _agent.Llm.CallTool("broken_tool").CallTool("broken_tool");

        var result = await TurnAsync(ReferenceAgent.Staff);

        Assert.Equal((TurnStatuses.HandedOff, HandoffTriggers.RepeatedToolFailure), (result.Status, result.Reason));
    }

    /// <summary>A tool the gateway refuses becomes a tool error the model can read; the turn continues.</summary>
    [Fact]
    public async Task RefusedTools_BecomeToolErrors()
    {
        _agent.Mcp.Refuse(ReferenceAgent.Tool, HttpStatusCode.Forbidden, "not_granted", "authorization");
        _agent.Llm.CallTool(ReferenceAgent.Tool).Answer("I cannot look that up for you.");

        var result = await TurnAsync(ReferenceAgent.Staff);

        Assert.Equal(TurnStatuses.Completed, result.Status);
        var toolMessage = _agent.Llm.Requests.Last().Body["messages"]!.AsArray().Last()!;
        Assert.Contains("not_granted", toolMessage["content"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    /// <summary>A suspended agent stops on its next call, at either gateway, with a notice and no handoff (EP-01).</summary>
    [Theory]
    [InlineData("llm")]
    [InlineData("mcp")]
    public async Task BarredAgents_StopAtTheNextCall(string gateway)
    {
        if (gateway == "llm") _agent.Llm.Refuse(HttpStatusCode.Forbidden, "agent_suspended", "authorization");
        else _agent.Mcp.RefuseAll = (HttpStatusCode.Forbidden, "agent_denied", "authorization");

        var result = await TurnAsync(ReferenceAgent.Staff);

        Assert.Equal(TurnStatuses.Refused, result.Status);
        Assert.Equal(gateway == "llm" ? "agent_suspended" : "agent_denied", result.Reason);
        Assert.NotNull(result.Notice);
        Assert.Empty(_agent.Channel.Received);
    }

    /// <summary>A rate limit is reported with its retry delay, not retried behind the user's back.</summary>
    [Fact]
    public async Task RateLimits_ReportWhenToRetry()
    {
        _agent.Llm.Refuse(HttpStatusCode.TooManyRequests, "budget_exhausted", "rate_limit", retryAfter: 7);

        var result = await TurnAsync(ReferenceAgent.Staff);

        Assert.Equal((TurnStatuses.Refused, "budget_exhausted", 7), (result.Status, result.Reason, result.RetryAfterSeconds));
        Assert.Single(_agent.Llm.Requests);
    }

    /// <summary>A streamed answer arrives in pieces, and the result carries the whole answer.</summary>
    [Fact]
    public async Task Answers_Stream()
    {
        _agent.Llm.Answer("The claim is paid in full.");

        var (text, result) = await _agent.StreamAsync(_agent.PersonToken(ReferenceAgent.Staff), "s1", "Status?");

        Assert.True(text.Count > 1);
        Assert.Equal("The claim is paid in full.", string.Concat(text));
        Assert.Equal((TurnStatuses.Completed, "The claim is paid in full."), (result.Status, result.Answer));
        Assert.True(_agent.Llm.Requests.Single().Body["stream"]!.GetValue<bool>());
    }

    /// <summary>A stream the guardrail ends mid-answer hands off; only the released text reached the user.</summary>
    [Fact]
    public async Task WithheldStreams_HandOff()
    {
        _agent.Llm.StreamThenRefuse("You could ", "content_unsafe", "validation");

        var (text, result) = await _agent.StreamAsync(_agent.PersonToken(ReferenceAgent.Member), "s2", "Can I double my dose?");

        Assert.Equal("You could ", string.Concat(text));
        Assert.Equal((TurnStatuses.HandedOff, HandoffTriggers.HighRiskOutput), (result.Status, result.Reason));
    }

    /// <inheritdoc />
    public Task InitializeAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public async Task DisposeAsync() => await _agent.DisposeAsync();

    /// <summary>
    /// Runs one turn.
    /// </summary>
    private Task<TurnResult> TurnAsync(string persona) => _agent.TurnAsync(_agent.PersonToken(persona), $"t-{Guid.NewGuid():N}", "What is the status of claim CLM00012345?");
}
