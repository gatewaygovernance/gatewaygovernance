using LlmGateway.Pipeline.Inspection;
using LlmGateway.Pipeline.Model;

namespace LlmGateway.Pipeline.Stages;

/// <summary>
/// completion-inspection: inspects a non-streamed answer before it is returned: the output text and the tool calls, because data leaving
/// through a tool call is still leaving. Tool-call arguments are inspected decoded, value by value (see
/// <see cref="InspectionSegments"/>). Streamed answers are inspected window by window by the streaming responder instead.
/// </summary>
/// <param name="inspector">Text inspector.</param>
public sealed class CompletionInspectionStage(TextInspector inspector) : ILlmStage
{
    /// <inheritdoc />
    public int Order => StageOrder.CompletionInspection;

    /// <inheritdoc />
    public async Task InvokeAsync(LlmContext context, LlmDelegate next)
    {
        await next(context);
        if (context.Streamed || context.Completion is not { } completion) return;

        var choices = completion.Choices.ToArray();
        var segments = new InspectionSegments();
        for (var c = 0; c < choices.Length; c++)
        {
            var at = c;
            var message = choices[at].Message;
            if (message.Text is { } text) segments.Add(text, redacted => choices[at] = choices[at] with { Message = choices[at].Message with { Content = [ContentPart.OfText(redacted)] } });
            for (var t = 0; t < (message.ToolCalls?.Count ?? 0); t++)
            {
                var call = t;
                segments.Add(message.ToolCalls![call].Name, null);
                segments.AddJson(message.ToolCalls[call].Arguments, redacted => choices[at] = choices[at] with
                {
                    Message = choices[at].Message with
                    {
                        ToolCalls = [.. choices[at].Message.ToolCalls!.Select((tc, i) => i == call ? tc with { Arguments = redacted } : tc)],
                    },
                });
            }
        }

        await segments.InspectAsync(inspector, context, InspectionHooks.Completion);
        context.Completion = completion with { Choices = choices };
    }
}
