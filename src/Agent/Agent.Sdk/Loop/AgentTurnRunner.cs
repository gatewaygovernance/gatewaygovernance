using System.Diagnostics;
using System.Text.Json;
using Agent.Sdk.Gateways;
using Agent.Sdk.Handoff;
using Agent.Sdk.Identity;
using Agent.Sdk.Prompts;
using Agent.Sdk.State;
using Agent.Sdk.Telemetry;
using Microsoft.Extensions.Options;

namespace Agent.Sdk.Loop;

/// <summary>
/// Runs one turn of the agent loop (AR-F07): the system prompt from the store, the conversation, the person's message,
/// then model calls and tool calls through the two gateways until the model answers or a bound stops the turn.
/// <list type="bullet">
/// <item><b>Bounds:</b> tool iterations, wall-clock time and tokens per turn; a stop is a structured result, a span
/// attribute and a handoff (AR-F11).</item>
/// <item><b>Refusals:</b> a guardrail block hands off; a barred agent stops at once (next-call deny); a rate limit
/// reports when to retry; nothing is retried that the gateways refused (AR-F04 structured denial handling).</item>
/// <item><b>Handoff:</b> the model can ask for a person with a built-in tool, for the user or when it is not
/// confident; repeated tool failures hand off too. A conversation with a person does not run.</item>
/// </list>
/// </summary>
/// <param name="llm">LLM gateway client.</param>
/// <param name="mcp">MCP gateway client.</param>
/// <param name="prompts">Prompt store.</param>
/// <param name="conversations">Conversation state.</param>
/// <param name="handoffs">Handoff primitive.</param>
/// <param name="audit">Audit.</param>
/// <param name="options">Agent options.</param>
/// <param name="routes">Handoff routes (the contract's).</param>
public sealed class AgentTurnRunner(
    LlmGatewayClient llm, McpGatewayClient mcp, IPromptStore prompts, ConversationStore conversations, HandoffService handoffs, ContextAudit audit,
    IOptions<AgentOptions> options, IHandoffRoutes routes)
{
    /// <summary>The built-in tool through which the model asks for a person.</summary>
    public const string HandoffTool = "request_human_handoff";

    private static readonly ToolDefinition HandoffDefinition = new(
        HandoffTool,
        "Hand the conversation to a person. Use it when the user asks for a person, or when you are not confident you can answer safely and correctly.",
        JsonDocument.Parse("""{"type":"object","properties":{"reason":{"type":"string","enum":["user_request","low_confidence"]}},"required":["reason"]}""").RootElement.Clone());

    private readonly AgentOptions _options = options.Value;

    /// <summary>
    /// Runs a turn.
    /// </summary>
    /// <param name="caller">The person.</param>
    /// <param name="conversationId">Conversation id.</param>
    /// <param name="text">The person's message.</param>
    /// <param name="onText">Receives answer text as it streams; <c>null</c> for a whole answer.</param>
    /// <param name="cancellationToken">Cancellation token (the caller went away).</param>
    /// <returns>The result.</returns>
    public async Task<TurnResult> RunAsync(AgentCaller caller, string conversationId, string text, Func<string, Task>? onText, CancellationToken cancellationToken)
    {
        using var activity = AgentTelemetry.Source.StartActivity($"invoke_agent {_options.Name}");
        activity?.SetTag(AgentTelemetry.Tags.Operation, "invoke_agent");
        activity?.SetTag(AgentTelemetry.Tags.AgentName, _options.Key);
        activity?.SetTag(AgentTelemetry.Tags.Persona, caller.Persona);
        activity?.SetTag(AgentTelemetry.Tags.ConversationId, conversationId);
        var started = Stopwatch.GetTimestamp();

        var trace = new TurnTrace();
        var result = await RunCoreAsync(caller, conversationId, text, onText, trace, cancellationToken);

        activity?.SetTag(AgentTelemetry.Tags.Status, result.Status);
        if (result.Status != TurnStatuses.Completed) activity?.SetStatus(ActivityStatusCode.Error, result.Reason);
        AgentTelemetry.Turns.Add(1, new KeyValuePair<string, object?>(AgentTelemetry.Tags.Status, result.Status));
        AgentTelemetry.TurnDuration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return result with
        {
            TraceId = activity?.TraceId.ToString(),
            Model = _options.Model,
            Tokens = trace.Tokens,
            Trajectory = _options.ExposeTrajectory ? trace.Steps : null,
        };
    }

    /// <summary>
    /// Hands a conversation to a person at the user's request, outside a turn.
    /// </summary>
    /// <param name="caller">The person.</param>
    /// <param name="conversationId">Conversation id.</param>
    /// <returns>The result.</returns>
    public async Task<TurnResult> RequestHandoffAsync(AgentCaller caller, string conversationId)
    {
        using var activity = AgentTelemetry.Source.StartActivity($"invoke_agent {_options.Name}");
        activity?.SetTag(AgentTelemetry.Tags.Operation, "invoke_agent");
        activity?.SetTag(AgentTelemetry.Tags.AgentName, _options.Key);
        activity?.SetTag(AgentTelemetry.Tags.ConversationId, conversationId);
        try
        {
            if (await routes.ForAsync(caller.Persona, CancellationToken.None) is null) return new TurnResult(conversationId, TurnStatuses.Refused, Reason: "persona_not_served");
        }
        catch (HandoffRoutesUnavailableException)
        {
            return new TurnResult(conversationId, TurnStatuses.Failed, Reason: "handoff_routes_unavailable");
        }

        var conversation = await conversations.GetAsync(caller, conversationId);
        if (conversation.State != ConversationState.Active) return Waiting(conversation, null, null);
        return Waiting(await handoffs.RaiseAsync(caller.SubjectKey, conversation, HandoffTriggers.UserRequest, CancellationToken.None), HandoffTriggers.UserRequest, null) with
        {
            TraceId = activity?.TraceId.ToString(),
        };
    }

    /// <summary>
    /// The loop.
    /// </summary>
    private async Task<TurnResult> RunCoreAsync(AgentCaller caller, string conversationId, string text, Func<string, Task>? onText, TurnTrace trace, CancellationToken cancellationToken)
    {
        try
        {
            if (await routes.ForAsync(caller.Persona, cancellationToken) is null) return new TurnResult(conversationId, TurnStatuses.Refused, Reason: "persona_not_served");
        }
        catch (HandoffRoutesUnavailableException)
        {
            return new TurnResult(conversationId, TurnStatuses.Failed, Reason: "handoff_routes_unavailable");
        }

        if (!audit.IsAccepting) return new TurnResult(conversationId, TurnStatuses.Failed, Reason: "audit_unavailable");

        var conversation = await conversations.GetAsync(caller, conversationId);
        if (conversation.State != ConversationState.Active) return Waiting(conversation, null, null);

        PromptVersion prompt;
        try
        {
            prompt = await prompts.GetAsync(_options.SystemPrompt, _options.PromptLabel, cancellationToken);
        }
        catch (PromptUnavailableException)
        {
            return new TurnResult(conversationId, TurnStatuses.Failed, Reason: "prompt_unavailable");
        }

        Activity.Current?.SetTag(AgentTelemetry.Tags.PromptVersion, prompt.Reference);
        var messages = new List<ChatMessage>(conversation.Messages) { new("user", text) };
        var bounds = _options.Bounds;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(bounds.Timeout);

        async Task<TurnResult> HandOffAsync(string trigger, string? stop = null)
        {
            if (stop is not null) Activity.Current?.SetTag(AgentTelemetry.Tags.StopReason, stop);
            trace.Steps.Add(new TrajectoryStep("handoff", trigger));
            AgentTelemetry.Handoffs.Add(1, new KeyValuePair<string, object?>(AgentTelemetry.Tags.HandoffTrigger, trigger));
            var handedOff = await handoffs.RaiseAsync(caller.SubjectKey, conversation with { Messages = messages }, trigger, CancellationToken.None);
            audit.Record(caller, ContextAudit.Write, conversationId);
            return Waiting(handedOff, stop ?? trigger, prompt);
        }

        try
        {
            await using var session = await mcp.OpenAsync(caller, deadline.Token);
            IReadOnlyList<ToolDefinition> tools = [.. session.Tools, HandoffDefinition];
            long tokens = 0;
            var rounds = 0;
            var failures = 0;
            while (true)
            {
                if (tokens >= bounds.MaxTokens) return await HandOffAsync(HandoffTriggers.BoundedStop, "max_tokens");

                var reply = await ChatAsync(caller, prompt, messages, tools, onText, deadline.Token);
                tokens += reply.TotalTokens;
                trace.Tokens = tokens;
                messages.Add(reply.Message);
                if (reply.Message.ToolCalls is not { Count: > 0 } calls)
                {
                    await conversations.SaveAsync(caller, conversation with { Messages = messages });
                    return new TurnResult(conversationId, TurnStatuses.Completed, reply.Message.Content, PromptVersion: prompt.Reference);
                }

                Activity.Current?.SetTag(AgentTelemetry.Tags.Iterations, ++rounds);
                if (rounds > bounds.MaxToolIterations) return await HandOffAsync(HandoffTriggers.BoundedStop, "max_tool_iterations");

                foreach (var call in calls)
                {
                    if (call.Name == HandoffTool)
                    {
                        return await HandOffAsync(call.Arguments.Contains(HandoffTriggers.UserRequest, StringComparison.Ordinal) ? HandoffTriggers.UserRequest : HandoffTriggers.LowConfidence);
                    }

                    var outcome = await ToolAsync(session, call, deadline.Token);
                    trace.Steps.Add(new TrajectoryStep("tool", call.Name, call.Arguments, outcome.IsError, outcome.Text.Length > 4000 ? outcome.Text[..4000] : outcome.Text));
                    messages.Add(new ChatMessage("tool", outcome.Text, ToolCallId: call.Id));
                    failures = outcome.IsError ? failures + 1 : 0;
                    if (failures >= bounds.MaxConsecutiveToolFailures) return await HandOffAsync(HandoffTriggers.RepeatedToolFailure);
                }
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return await HandOffAsync(HandoffTriggers.BoundedStop, "timeout");
        }
        catch (GatewayRefusal refusal)
        {
            Activity.Current?.SetTag(AgentTelemetry.Tags.RefusalReason, refusal.Reason);
            Activity.Current?.SetTag(AgentTelemetry.Tags.RefusalClass, refusal.Class);
            trace.Steps.Add(new TrajectoryStep("refusal", refusal.Reason));
            if (refusal.GuardrailBlock) return await HandOffAsync(refusal.Reason == "content_unsafe" ? HandoffTriggers.HighRiskOutput : HandoffTriggers.GuardrailBlock);

            await conversations.SaveAsync(caller, conversation with { Messages = messages });
            return refusal.Class switch
            {
                RefusalClasses.Upstream => new TurnResult(conversationId, TurnStatuses.Failed, Reason: refusal.Reason, PromptVersion: prompt.Reference),
                RefusalClasses.RateLimit => new TurnResult(conversationId, TurnStatuses.Refused, Reason: refusal.Reason, PromptVersion: prompt.Reference,
                    RetryAfterSeconds: refusal.RetryAfter is { } retry ? (int)Math.Ceiling(retry.TotalSeconds) : null),
                _ => new TurnResult(conversationId, TurnStatuses.Refused, Reason: refusal.Reason, PromptVersion: prompt.Reference,
                    Notice: refusal.AgentBarred ? "This assistant is not available right now. Please use your usual service channel." : null),
            };
        }
        catch (Exception ex) when (ex is AgentIdentityUnavailableException or HttpRequestException)
        {
            return new TurnResult(conversationId, TurnStatuses.Failed, Reason: ex is AgentIdentityUnavailableException ? "agent_identity_unavailable" : "gateway_unavailable", PromptVersion: prompt.Reference);
        }
    }

    /// <summary>
    /// One model call, in its own span.
    /// </summary>
    private async Task<ModelReply> ChatAsync(
        AgentCaller caller, PromptVersion prompt, List<ChatMessage> messages, IReadOnlyList<ToolDefinition> tools, Func<string, Task>? onText, CancellationToken cancellationToken)
    {
        using var span = AgentTelemetry.Source.StartActivity($"chat {_options.Model}", ActivityKind.Client);
        span?.SetTag(AgentTelemetry.Tags.Operation, "chat");
        span?.SetTag(AgentTelemetry.Tags.Model, _options.Model);
        span?.SetTag(AgentTelemetry.Tags.PromptVersion, prompt.Reference);
        var reply = await llm.CompleteAsync(caller, prompt, [new ChatMessage("system", prompt.Text), .. messages], tools, onText, cancellationToken);
        span?.SetTag(AgentTelemetry.Tags.Tokens, reply.TotalTokens);
        return reply;
    }

    /// <summary>
    /// One tool call, in its own span. A refusal of the tool alone becomes a tool error the model can read; a barred
    /// agent or a guardrail block ends the turn.
    /// </summary>
    private static async Task<ToolOutcome> ToolAsync(ToolSession session, ToolCall call, CancellationToken cancellationToken)
    {
        using var span = AgentTelemetry.Source.StartActivity($"execute_tool {call.Name}", ActivityKind.Client);
        span?.SetTag(AgentTelemetry.Tags.Operation, "execute_tool");
        span?.SetTag(AgentTelemetry.Tags.Tool, call.Name);
        try
        {
            return await session.CallAsync(call, cancellationToken);
        }
        catch (GatewayRefusal refusal) when (!refusal.AgentBarred && !refusal.GuardrailBlock && refusal.Class != RefusalClasses.RateLimit)
        {
            span?.SetTag(AgentTelemetry.Tags.RefusalReason, refusal.Reason);
            return new ToolOutcome($"The tool call was refused ({refusal.Reason}).", IsError: true);
        }
    }

    /// <summary>
    /// The result for a conversation a person has.
    /// </summary>
    private static TurnResult Waiting(Conversation conversation, string? reason, PromptVersion? prompt) => new(
        conversation.Id,
        conversation.State switch
        {
            ConversationState.Held => TurnStatuses.Held,
            ConversationState.Closed => TurnStatuses.Closed,
            _ => TurnStatuses.HandedOff,
        },
        Reason: reason,
        Notice: conversation.Notice,
        HandoffId: conversation.HandoffId,
        PromptVersion: prompt?.Reference);

    /// <summary>
    /// What a turn did, collected as it runs.
    /// </summary>
    private sealed class TurnTrace
    {
        /// <summary>Steps in order.</summary>
        public List<TrajectoryStep> Steps { get; } = [];

        /// <summary>Tokens used so far.</summary>
        public long Tokens { get; set; }
    }
}
