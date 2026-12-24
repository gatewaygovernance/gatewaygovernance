using LlmGateway.Pipeline.Inspection;
using LlmGateway.Pipeline.Model;

namespace LlmGateway.Pipeline.Stages;

/// <summary>
/// prompt-inspection: inspects everything the request sends upstream: message text and names, tool-call names and arguments, tool
/// names, descriptions and parameter schemas, the tool choice, the response format and the stop sequences. JSON is
/// inspected decoded, value by value (see <see cref="InspectionSegments"/>). Prompt injection is looked for in
/// <c>user</c> and <c>tool</c> messages, because tool results are where indirect injection arrives, and in tool
/// definitions, which come from the servers behind the tools; never in the agent's own <c>system</c> message.
/// Embeddings inputs are inspected the same way. Redacted text replaces the original before the provider sees it.
/// </summary>
/// <param name="inspector">Text inspector.</param>
public sealed class PromptInspectionStage(TextInspector inspector) : ILlmStage
{
    /// <inheritdoc />
    public int Order => StageOrder.PromptInspection;

    /// <inheritdoc />
    public async Task InvokeAsync(LlmContext context, LlmDelegate next)
    {
        if (context.Chat is { } chat)
        {
            context.Chat = await InspectAsync(context, chat);
        }
        else if (context.Embedding is { } embedding)
        {
            var segments = embedding.Inputs.Select((text, i) => new InspectedSegment(i, text, ScanInjection: true)).ToList();
            var decision = await inspector.InspectAsync(context, InspectionHooks.Prompt, segments);
            if (decision.Block is { } block) throw block;
            if (decision.Redactions.Count > 0)
            {
                context.Embedding = embedding with { Inputs = [.. segments.Select(s => TextInspector.Redact(s.Text, decision.Redactions.Where(r => r.Segment == s.Index)))] };
            }
        }

        await next(context);
    }

    /// <summary>
    /// Inspects a chat request and returns it with every redaction written back.
    /// </summary>
    private async Task<ChatRequest> InspectAsync(LlmContext context, ChatRequest chat)
    {
        var messages = chat.Messages.ToArray();
        var tools = chat.Tools.ToArray();
        var stop = chat.Sampling.Stop?.ToArray();
        var toolChoice = chat.ToolChoice;
        var responseFormat = chat.ResponseFormat;
        var segments = new InspectionSegments();

        for (var m = 0; m < messages.Length; m++) AddMessage(segments, messages, m);
        for (var t = 0; t < tools.Length; t++)
        {
            var at = t;
            segments.Add(tools[at].Name, null);
            if (tools[at].Description is { } description) segments.Add(description, text => tools[at] = tools[at] with { Description = text }, scanInjection: true);
            if (tools[at].Parameters is { } parameters) segments.AddJson(parameters, json => tools[at] = tools[at] with { Parameters = json }, scanInjection: true);
        }

        if (toolChoice is { } choice) segments.AddJson(choice, json => toolChoice = json);
        if (responseFormat is { } format) segments.AddJson(format, json => responseFormat = json);
        for (var s = 0; s < (stop?.Length ?? 0); s++)
        {
            var at = s;
            segments.Add(stop![at], text => stop![at] = text);
        }

        await segments.InspectAsync(inspector, context, InspectionHooks.Prompt);
        return chat with { Messages = messages, Tools = tools, ToolChoice = toolChoice, ResponseFormat = responseFormat, Sampling = chat.Sampling with { Stop = stop } };
    }

    /// <summary>
    /// Adds one message's text parts, name and tool calls; redactions replace the message in <paramref name="messages"/>.
    /// </summary>
    private static void AddMessage(InspectionSegments segments, ChatMessage[] messages, int m)
    {
        var message = messages[m];
        var injectable = message.Role is ChatRoles.User or ChatRoles.Tool;
        for (var p = 0; p < message.Content.Count; p++)
        {
            var part = p;
            if (message.Content[part].Text is not { } text) continue;
            segments.Add(text, redacted => messages[m] = messages[m] with
            {
                Content = [.. messages[m].Content.Select((c, i) => i == part ? c with { Text = redacted } : c)],
            }, injectable);
        }

        if (message.Name is { } name) segments.Add(name, null, injectable);
        for (var c = 0; c < (message.ToolCalls?.Count ?? 0); c++)
        {
            var call = c;
            segments.Add(message.ToolCalls![call].Name, null);
            segments.AddJson(message.ToolCalls[call].Arguments, redacted => messages[m] = messages[m] with
            {
                ToolCalls = [.. messages[m].ToolCalls!.Select((tc, i) => i == call ? tc with { Arguments = redacted } : tc)],
            });
        }
    }
}
