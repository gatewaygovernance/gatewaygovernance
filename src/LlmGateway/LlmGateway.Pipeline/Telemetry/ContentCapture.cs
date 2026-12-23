using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LlmGateway.Pipeline.Inspection;
using LlmGateway.Pipeline.Model;
using Microsoft.Extensions.Options;
using Platform.Guardrail.Contract;
using Platform.Observability;

namespace LlmGateway.Pipeline.Telemetry;

/// <summary>
/// Optional capture of prompts and completions on the call span (ADR-0017 decision 8), as the OTel GenAI opt-in
/// attributes <c>gen_ai.input.messages</c> and <c>gen_ai.output.messages</c>. A prompt can carry anything the agent's
/// tools ever returned, so capture happens only when all three hold: <c>Telemetry:ContentCapture</c> is
/// <c>permitted</c>; the agent has grants and every one of them allows capture; and no active profile forbids it.
/// Captured text is first redacted with every configured pack, whatever the inspection mode, and truncated. If the
/// redaction cannot run, nothing is captured. Audit never carries content.
/// </summary>
/// <param name="guardrail">Guardrail.</param>
/// <param name="options">Telemetry settings.</param>
public sealed class ContentCapture(IGuardrailClient guardrail, IOptions<TelemetryOptions> options)
{
    /// <summary>
    /// Returns whether the call's content may be captured.
    /// </summary>
    /// <param name="context">Call context, with policy resolved.</param>
    /// <returns><c>true</c> when every condition holds.</returns>
    public bool IsAllowed(LlmContext context) =>
        options.Value.ContentCapture == TelemetryOptions.CapturePermitted
        && context.Policy is { Grants.Count: > 0 } policy
        && policy.Grants.All(g => g.CaptureContent)
        && policy.Compliance?.ContentCaptureForbidden != true;

    /// <summary>
    /// Records the redacted, truncated prompt and answer on the span when allowed.
    /// </summary>
    /// <param name="activity">Call span.</param>
    /// <param name="context">Call context, completed.</param>
    /// <returns>A task completing when recorded.</returns>
    public async Task CaptureAsync(Activity? activity, LlmContext context)
    {
        if (activity is null || !IsAllowed(context)) return;

        List<(string Role, string Text)> input = context.Chat?.Messages.Select(m => (m.Role, m.Text ?? string.Empty)).ToList()
                                                ?? context.Embedding?.Inputs.Select(i => (ChatRoles.User, i)).ToList()
                                                ?? [];
        List<(string Role, string Text)> output = context.Completion?.Choices
            .SelectMany(c => (c.Message.ToolCalls ?? []).Select(t => (ChatRoles.Assistant, t.Arguments)).Prepend((ChatRoles.Assistant, c.Message.Text ?? string.Empty)))
            .ToList() ?? [];
        var texts = input.Concat(output).Select(m => m.Text).ToList();
        if (texts.Count == 0) return;

        GuardrailVerdictV1 verdict;
        try
        {
            var packs = InspectionDefaults.Packs.Concat(context.RequiredPolicy.Compliance?.Detectors.Select(d => d.Pack) ?? []).Distinct(StringComparer.Ordinal).ToList();
            verdict = await guardrail.InspectAsync(
                new GuardrailRequestV1(context.TraceId, [.. texts.Select((t, i) => new GuardrailSegmentV1(i, t))], Packs: packs, ScanInjection: false),
                CancellationToken.None);
        }
        catch (GuardrailUnavailableException)
        {
            return;
        }

        var redacted = texts.Select((t, i) => TextInspector.Redact(t, verdict.Findings.Where(f => f.Segment == i).Select(f => new RedactionSpan(i, f.Start, f.Length, f.Kind)))).ToList();
        activity.SetTag("gen_ai.input.messages", Serialize(input.Select((m, i) => (m.Role, redacted[i]))));
        activity.SetTag("gen_ai.output.messages", Serialize(output.Select((m, i) => (m.Role, redacted[input.Count + i]))));
    }

    /// <summary>
    /// Serializes messages as the GenAI attribute shape, truncated to the configured size.
    /// </summary>
    private string Serialize(IEnumerable<(string Role, string Text)> messages)
    {
        var json = new JsonArray([.. messages.Select(m => (JsonNode)new JsonObject
        {
            ["role"] = m.Role,
            ["parts"] = new JsonArray(new JsonObject { ["type"] = "text", ["content"] = m.Text }),
        })]).ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var max = options.Value.ContentCaptureMaxBytes;
        if (Encoding.UTF8.GetByteCount(json) <= max) return json;

        var bytes = Encoding.UTF8.GetBytes(json);
        return Encoding.UTF8.GetString(bytes, 0, max).TrimEnd('�') + "…[truncated]";
    }
}
