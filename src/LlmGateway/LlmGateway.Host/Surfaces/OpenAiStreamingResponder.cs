using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using LlmGateway.Pipeline;
using LlmGateway.Pipeline.Controls;
using LlmGateway.Pipeline.Errors;
using LlmGateway.Pipeline.Inspection;
using LlmGateway.Pipeline.Model;
using LlmGateway.Pipeline.Providers;
using LlmGateway.Pipeline.Stages;
using Platform.Controls;

namespace LlmGateway.Host.Surfaces;

/// <summary>
/// Streams a chat completion to the agent as OpenAI server-sent events, inspecting the output over a held-back window
/// (ADR-0017 decision 7). Text is released only after the window it falls in has been inspected: pattern detectors
/// find matches of bounded length, so holding back <see cref="StreamingInspectionSettings.WindowChars"/> characters is
/// as safe as buffering the whole answer while keeping the stream usable. Each inspection also reads up to a window of
/// text already released, because a label (<c>Member ID:</c>) precedes the value it marks; findings that reach into the
/// text being released are acted on, and one that starts in released text, which can no longer be redacted, blocks.
/// Text is released in steps of half a window, so the guardrail runs once per step rather than once per chunk. In block
/// mode a finding ends the stream with an error event; in redact mode the held text is rewritten before release.
/// Tool calls are held until complete and inspected whole, their arguments decoded value by value. Failover happens
/// only before the first event reaches the agent.
/// </summary>
/// <param name="failover">Binding failover.</param>
/// <param name="inspector">Text inspector.</param>
/// <param name="controls">The gateway's controls.</param>
public sealed class OpenAiStreamingResponder(ProviderFailover failover, TextInspector inspector, IControls controls) : IStreamingResponder
{
    /// <inheritdoc />
    public async Task StreamAsync(LlmContext context, ChatRequest request)
    {
        var started = Stopwatch.GetTimestamp();
        var (events, first) = await failover.OpenStreamAsync(context, request);
        await using var _ = events;

        var http = context.Http;
        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        context.Streamed = true;

        var window = Math.Max(
            StreamingInspectionSettings.MinimumWindowChars,
            controls.SettingsFor<CompletionInspectionSettings>(LlmControls.CompletionInspection)?.Streaming.WindowChars ?? new StreamingInspectionSettings().WindowChars);
        var state = new StreamState(context, window, started);
        var step = window / 2;
        try
        {
            for (var current = first; current is not null; current = await events.MoveNextAsync() ? events.Current : null)
            {
                state.Apply(current);
                if (state.Held >= window + step) await ReleaseAsync(state, state.Text.Length - window);
            }

            await ReleaseAsync(state, state.Text.Length);
            await FinishAsync(state, request);
        }
        catch (UpstreamException ex)
        {
            await FailAsync(state, ProviderFailover.Rejection(ex));
        }
        catch (LlmRejection rejection)
        {
            await FailAsync(state, rejection);
        }
        finally
        {
            Record(state, request);
        }
    }

    /// <summary>
    /// Inspects the held text, after up to a window of released text as context, and releases it up to a position.
    /// Findings reaching into <c>[Released, upTo)</c> are acted on; one starting before <c>Released</c> cannot be
    /// redacted, so redacting it blocks.
    /// </summary>
    private async Task ReleaseAsync(StreamState state, int upTo)
    {
        if (upTo <= state.Released) return;
        var from = Math.Max(0, state.Released - state.Window);
        var inspected = state.Text.ToString(from, state.Text.Length - from);
        var released = state.Released - from;
        var releasing = upTo - from;
        var decision = await inspector.InspectAsync(
            state.Context,
            InspectionHooks.Completion,
            [new InspectedSegment(0, inspected)],
            actOn: f => f.Start < releasing && f.Start + Math.Max(f.Length, 1) > released,
            unredactable: f => f.Start < released);
        if (decision.Block is { } block) throw block;
        if (decision.Redactions.Count > 0)
        {
            var held = inspected[released..];
            var (redacted, releaseAt) = RedactHeld(held, [.. decision.Redactions.Select(r => r with { Start = r.Start - released })], releasing - released);
            state.Text.Remove(state.Released, held.Length).Append(redacted);
            upTo = state.Released + releaseAt;
        }

        await WriteAsync(state, Delta(new JsonObject { ["content"] = state.Text.ToString(state.Released, upTo - state.Released) }, null));
        state.Released = upTo;
    }

    /// <summary>
    /// Inspects the completed tool calls, then sends them, the finish reason and, when asked, the usage.
    /// </summary>
    private async Task FinishAsync(StreamState state, ChatRequest request)
    {
        if (state.ToolCalls.Count > 0)
        {
            var calls = state.ToolCalls.OrderBy(c => c.Key).Select(c => c.Value).ToList();
            var segments = new InspectionSegments();
            foreach (var call in calls)
            {
                if (call.Name is { } name) segments.Add(name, null);
                segments.AddJson(call.Arguments.ToString(), redacted => call.Arguments.Clear().Append(redacted));
            }

            await segments.InspectAsync(inspector, state.Context, InspectionHooks.Completion);
            var toolCalls = new JsonArray();
            for (var i = 0; i < calls.Count; i++)
            {
                var arguments = calls[i].Arguments.ToString();
                toolCalls.Add(new JsonObject
                {
                    ["index"] = i,
                    ["id"] = calls[i].Id,
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = calls[i].Name, ["arguments"] = arguments },
                });
            }

            await WriteAsync(state, Delta(new JsonObject { ["tool_calls"] = toolCalls }, null));
        }

        await WriteAsync(state, Delta(new JsonObject(), state.FinishReason ?? "stop"));
        if (request.IncludeUsage)
        {
            var usage = state.Usage(request);
            await WriteAsync(state, _ => Chunk(state.Context, new JsonArray(), OpenAiResponses.Usage(usage)));
        }

        await WriteRawAsync(state.Context, "data: [DONE]\n\n");
    }

    /// <summary>
    /// Ends the stream with an error event; the rejection is rethrown so the call is audited as refused.
    /// </summary>
    private static async Task FailAsync(StreamState state, LlmRejection rejection)
    {
        if (!state.Context.Http.RequestAborted.IsCancellationRequested)
        {
            await WriteRawAsync(state.Context, $"data: {OpenAiResponses.Error(rejection).ToJsonString()}\n\n");
            await WriteRawAsync(state.Context, "data: [DONE]\n\n");
        }

        throw rejection;
    }

    /// <summary>
    /// Records the answer and the usage charged: the provider's, or input plus the output the gateway counted. Never zero.
    /// </summary>
    private static void Record(StreamState state, ChatRequest request)
    {
        var calls = state.ToolCalls.OrderBy(c => c.Key).Select(c => new ToolCall(c.Value.Id ?? string.Empty, c.Value.Name ?? string.Empty, c.Value.Arguments.ToString())).ToList();
        var message = new ChatMessage(ChatRoles.Assistant, state.Released > 0 ? [ContentPart.OfText(state.Text.ToString(0, state.Released))] : [], calls.Count > 0 ? calls : null);
        state.Context.Completion = new ChatCompletion(state.UpstreamModel ?? state.Context.ServedBy?.UpstreamModel ?? string.Empty, [new ChatChoice(0, message, state.FinishReason)], state.Usage(request));
        state.Context.Usage = state.Context.Completion.Usage;
    }

    /// <summary>
    /// Redacts held text and maps the release point onto the result. Every span starts in the held text, before the
    /// release point (the window acts only on those); a span reaching past it is released whole, as its replacement.
    /// </summary>
    private static (string Text, int ReleaseAt) RedactHeld(string held, IReadOnlyList<RedactionSpan> spans, int releasing)
    {
        var builder = new StringBuilder(held.Length);
        var position = 0;
        foreach (var span in spans.Where(s => s.Length > 0).OrderBy(s => s.Start))
        {
            var end = Math.Min(held.Length, span.Start + span.Length);
            if (end <= position) continue;
            builder.Append(held, position, Math.Max(0, span.Start - position)).Append("[REDACTED:").Append(span.Kind).Append(']');
            position = end;
        }

        var releaseAt = builder.Length + Math.Max(0, releasing - position);
        return (builder.Append(held, position, held.Length - position).ToString(), releaseAt);
    }

    /// <summary>
    /// A content chunk for choice 0.
    /// </summary>
    private static Func<StreamState, JsonObject> Delta(JsonObject delta, string? finish) => state =>
    {
        if (!state.SentRole)
        {
            delta["role"] = ChatRoles.Assistant;
            state.SentRole = true;
        }

        return Chunk(state.Context, new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finish }), null);
    };

    /// <summary>
    /// A chunk envelope.
    /// </summary>
    private static JsonObject Chunk(LlmContext context, JsonArray choices, JsonObject? usage)
    {
        var chunk = new JsonObject
        {
            ["id"] = context.RequestId,
            ["object"] = "chat.completion.chunk",
            ["created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["model"] = OpenAiResponses.ModelName(context),
            ["choices"] = choices,
        };
        if (usage is not null) chunk["usage"] = usage;
        return chunk;
    }

    /// <summary>
    /// Writes one event and notes the time to the first token.
    /// </summary>
    private static async Task WriteAsync(StreamState state, Func<StreamState, JsonObject> chunk)
    {
        state.Context.TimeToFirstTokenMs ??= Stopwatch.GetElapsedTime(state.Started).TotalMilliseconds;
        await WriteRawAsync(state.Context, $"data: {chunk(state).ToJsonString()}\n\n");
    }

    /// <summary>
    /// Writes and flushes raw event text.
    /// </summary>
    private static async Task WriteRawAsync(LlmContext context, string text)
    {
        await context.Http.Response.WriteAsync(text, context.Http.RequestAborted);
        await context.Http.Response.Body.FlushAsync(context.Http.RequestAborted);
    }

    /// <summary>
    /// What the stream has produced so far.
    /// </summary>
    /// <param name="context">Call context.</param>
    /// <param name="window">Held-back characters.</param>
    /// <param name="started">When the upstream call started.</param>
    private sealed class StreamState(LlmContext context, int window, long started)
    {
        /// <summary>Call context.</summary>
        public LlmContext Context { get; } = context;

        /// <summary>Held-back characters.</summary>
        public int Window { get; } = window;

        /// <summary>When the upstream call started.</summary>
        public long Started { get; } = started;

        /// <summary>Output text received (redacted where inspection said so).</summary>
        public StringBuilder Text { get; } = new();

        /// <summary>Characters of <see cref="Text"/> released to the agent.</summary>
        public int Released { get; set; }

        /// <summary>Characters received but not yet released.</summary>
        public int Held => Text.Length - Released;

        /// <summary>Whether the assistant role was sent.</summary>
        public bool SentRole { get; set; }

        /// <summary>Tool calls by index.</summary>
        public Dictionary<int, (string? Id, string? Name, StringBuilder Arguments)> ToolCalls { get; } = [];

        /// <summary>Finish reason.</summary>
        public string? FinishReason { get; private set; }

        /// <summary>Usage the provider reported.</summary>
        public TokenUsage? Reported { get; private set; }

        /// <summary>Model the provider reported.</summary>
        public string? UpstreamModel { get; private set; }

        /// <summary>
        /// Folds an event into the state.
        /// </summary>
        /// <param name="streamEvent">Event.</param>
        public void Apply(ChatStreamEvent streamEvent)
        {
            UpstreamModel ??= streamEvent.UpstreamModel;
            if (streamEvent.Text is { } text) Text.Append(text);
            if (streamEvent.FinishReason is { } finish) FinishReason = finish;
            if (streamEvent.Usage is { } usage) Reported = usage;
            if (streamEvent.ToolCall is { } call)
            {
                var (id, name, arguments) = ToolCalls.TryGetValue(call.Index, out var existing) ? existing : (null, null, new StringBuilder());
                ToolCalls[call.Index] = (id ?? call.Id, name ?? call.Name, arguments.Append(call.Arguments));
            }
        }

        /// <summary>
        /// The usage to charge: the provider's, or the estimated input plus the counted output.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Usage, never zero.</returns>
        public TokenUsage Usage(ChatRequest request) =>
            Reported ?? new TokenUsage(
                RoutingStage.EstimateInputTokens(request),
                ((long)Text.Length + ToolCalls.Values.Sum(c => (long)c.Arguments.Length)) / RoutingStage.CharactersPerToken + 1);
    }
}
