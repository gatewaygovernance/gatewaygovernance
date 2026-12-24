using System.Text;
using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.Controls;
using Gateway.Core.Errors;
using Gateway.Core.Inspection;
using Gateway.Core.Pipeline;
using Gateway.Core.Policy;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Alerts;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Policy.Client;

namespace Gateway.Inspection;

/// <summary>
/// Inspects a tool result before it reaches the agent (result-inspection, response path). The per-tool mode is raised to the
/// inspection policy's floor for the agent's tier and the caller's persona, and active suppressions clear the
/// violations they cover (ADR-0015). Every hook runs; the strictest violation decides: <c>block</c> withholds the result, <c>redact</c> masks violating spans, <c>flag</c>/<c>sample</c> forward and
/// alert. Missing settings, an unavailable pack, a failing hook, an oversized result or a text blob that does not
/// decode fail closed under the strictest active mode. The content-free report is kept on the request for audit.
/// </summary>
/// <param name="hooks">Inspection hooks.</param>
/// <param name="options">Inspection options.</param>
/// <param name="controls">The gateway's controls (result-inspection mode).</param>
/// <param name="alerts">Sponsor alert publisher.</param>
/// <param name="clock">Time source.</param>
/// <param name="logger">Logger.</param>
public sealed class ResultInspector(
    IEnumerable<IInspectionHook> hooks,
    IOptions<InspectionOptions> options,
    IControls controls,
    ISponsorAlertPublisher alerts,
    TimeProvider clock,
    ILogger<ResultInspector> logger)
{
    private readonly IReadOnlyList<IInspectionHook> _hooks = hooks.ToList();

    /// <summary>
    /// Inspects (and possibly redacts) a result in place.
    /// </summary>
    /// <param name="context">Request context (policy, persona, trace id).</param>
    /// <param name="toolName">Exposed tool name.</param>
    /// <param name="toolMode">Per-tool mode override from the catalog, if any.</param>
    /// <param name="grantedDataClasses">Data classes the persona's grant allows.</param>
    /// <param name="result">The tool result object; modified in place when redacted.</param>
    /// <returns>A task completing when inspection passes.</returns>
    /// <exception cref="GatewayRejection">403 <c>inspection_blocked</c>, or 503 <c>inspection_unavailable</c>.</exception>
    public Task InspectAsync(GatewayContext context, string toolName, string? toolMode, IReadOnlySet<string> grantedDataClasses, JsonNode result) =>
        InspectAsync(context, toolName, toolMode, grantedDataClasses, ResultSegments.ForTool(result));

    /// <summary>
    /// Inspects (and possibly redacts) any server output in place: a tool result, a rendered prompt, resource contents
    /// or input requests, collected by the matching <see cref="ResultSegments"/> factory.
    /// </summary>
    /// <param name="context">Request context (policy, persona, trace id).</param>
    /// <param name="toolName">Exposed capability name (tool, prompt or resource).</param>
    /// <param name="toolMode">Per-capability mode override from the catalog, if any.</param>
    /// <param name="grantedDataClasses">Data classes the persona's grant allows.</param>
    /// <param name="segments">The output's inspectable text; written back when redacted.</param>
    /// <returns>A task completing when inspection passes.</returns>
    /// <exception cref="GatewayRejection">403 <c>inspection_blocked</c>, or 503 <c>inspection_unavailable</c>.</exception>
    public async Task InspectAsync(GatewayContext context, string toolName, string? toolMode, IReadOnlySet<string> grantedDataClasses, ResultSegments segments)
    {
        var mode = Mode(context);
        if (mode == ControlMode.Off) return;

        var compliance = context.RequiredPolicy.Compliance
                         ?? throw GatewayRejection.Unavailable(GatewayReasons.InspectionUnavailable, "Compliance settings are missing from the policy.");
        var settings = options.Value;
        var floor = InspectionPolicy.Floor(settings.Policy, context.RequiredPolicy.RiskTier, context.Subject?.Persona);
        var request = new InspectionRequest(
            toolName,
            toolMode is null ? floor : InspectionModes.Strictest(InspectionModes.Parse(toolMode), floor),
            context.Subject?.Persona,
            grantedDataClasses,
            segments.Segments,
            context.TraceId,
            compliance,
            Random.Shared.NextDouble() < settings.SampleRate);

        var findings = segments.TotalCharacters > settings.MaxInspectedCharacters
            ? [new InspectionFinding("inspector", "size-limit", 0, 0, 0, [], StrictestActiveMode(request))]
            : InspectionPolicy.Suppress(
                await RunHooksAsync(request, context.Http.RequestAborted), settings.Suppressions, ResolvedCapability.Of(context)?.Server.Key, toolName, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
        findings.AddRange(segments.UndecodableSegments.Select(s => new InspectionFinding("inspector", "undecodable-text", s, 0, 0, [], StrictestActiveMode(request))));

        var report = await DecideAsync(context, request, segments, mode == ControlMode.Audit ? Audited(context, findings) : findings);
        context.Inspection = report;
        GatewayTelemetry.InspectionOutcomes.Add(1, new KeyValuePair<string, object?>("outcome", report.Outcome.ToString().ToLowerInvariant()));
        if (report.Outcome == InspectionOutcome.Blocked) throw GatewayRejection.InspectionBlocked("The result was withheld by inspection.");
    }

    /// <summary>
    /// Returns the result-inspection mode for the request's server and agent.
    /// </summary>
    private ControlMode Mode(GatewayContext context)
    {
        var server = ResolvedCapability.Of(context)?.Server.Key;
        return controls.ModeFor(
            GatewayControls.ResultInspection, context.RequiredPolicy, clock.GetUtcNow(), server is null ? null : ControlTarget.Server(server));
    }

    /// <summary>
    /// result-inspection in audit mode: violations that would block or redact are kept as flags (alerted and audited) and recorded
    /// as an audit finding, so the result passes unchanged.
    /// </summary>
    private static List<InspectionFinding> Audited(GatewayContext context, List<InspectionFinding> findings)
    {
        if (findings.Any(f => f.Violation > InspectionMode.Flag)) ControlAudit.Record(context, GatewayControls.ResultInspection, GatewayReasons.InspectionBlocked);
        return [.. findings.Select(f => f.Violation > InspectionMode.Flag ? f with { Violation = InspectionMode.Flag } : f)];
    }

    /// <summary>
    /// Runs every hook; a hook failure becomes a violation under the strictest active mode.
    /// </summary>
    private async Task<List<InspectionFinding>> RunHooksAsync(InspectionRequest request, CancellationToken cancellationToken)
    {
        var findings = new List<InspectionFinding>();
        foreach (var hook in _hooks)
        {
            try
            {
                findings.AddRange(await hook.InspectAsync(request, cancellationToken));
            }
            catch (Exception ex) when (ex is not GatewayRejection and not OperationCanceledException)
            {
                logger.LogError(ex, "Inspection hook {Hook} failed (trace {TraceId}); failing closed.", hook.Name, request.TraceId);
                findings.Add(new InspectionFinding(hook.Name, "hook-failure", 0, 0, 0, [], StrictestActiveMode(request)));
            }
        }

        return findings;
    }

    /// <summary>
    /// Applies the strictest violation, alerts on any violation and builds the report.
    /// </summary>
    private async Task<InspectionReport> DecideAsync(GatewayContext context, InspectionRequest request, ResultSegments segments, List<InspectionFinding> findings)
    {
        var violations = findings.Where(f => f.Violation is not null).ToList();
        var strictest = violations.Count == 0 ? (InspectionMode?)null : violations.Max(f => f.Violation!.Value);
        var redacted = strictest == InspectionMode.Redact ? Redact(segments, violations.Where(v => v.Violation == InspectionMode.Redact)) : 0;
        var outcome = strictest switch
        {
            null => InspectionOutcome.Passed,
            InspectionMode.Block => InspectionOutcome.Blocked,
            InspectionMode.Redact => InspectionOutcome.Redacted,
            _ => InspectionOutcome.Flagged,
        };

        var report = new InspectionReport(
            outcome,
            findings.SelectMany(f => f.DataClasses).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(),
            violations.GroupBy(v => $"{v.Hook}/{v.Kind}").ToDictionary(g => g.Key, g => g.Count()),
            redacted,
            segments.UninspectedItems,
            request.Sampled);

        if (outcome != InspectionOutcome.Passed)
        {
            var policy = context.RequiredPolicy;
            await alerts.PublishAsync(
                SponsorAlert.For(
                    policy,
                    $"inspection_{outcome.ToString().ToLowerInvariant()}",
                    outcome == InspectionOutcome.Blocked ? AlertSeverity.Critical : AlertSeverity.Warn,
                    Describe(request.ToolName, report),
                    context.TraceId,
                    clock.GetUtcNow()),
                context.Http.RequestAborted);
        }

        return report;
    }

    /// <summary>
    /// Masks violating spans (merging overlaps) and writes the segments back. A whole-segment marker (length 0) masks
    /// the entire segment.
    /// </summary>
    /// <returns>Number of masked spans.</returns>
    private static int Redact(ResultSegments segments, IEnumerable<InspectionFinding> violations)
    {
        var count = 0;
        foreach (var group in violations.GroupBy(v => v.Segment))
        {
            var text = segments.Segments[group.Key].Text;
            var builder = new StringBuilder(text);
            var end = int.MaxValue;
            foreach (var finding in group.OrderByDescending(f => f.Start).ThenByDescending(f => f.Length))
            {
                var (start, length) = finding.Length == 0 ? (0, text.Length) : (finding.Start, finding.Length);
                if (start + length > end) length = Math.Max(0, end - start);
                if (length == 0 && finding.Length != 0) continue;
                builder.Remove(start, length).Insert(start, $"[REDACTED:{finding.Kind}]");
                end = start;
                count++;
            }

            segments.Replace(group.Key, builder.ToString());
        }

        return count;
    }

    /// <summary>
    /// The strictest mode any active detector (or the prompt-injection scanner) could apply, for fail-closed decisions.
    /// </summary>
    private InspectionMode StrictestActiveMode(InspectionRequest request)
    {
        var modes = request.Compliance.Detectors.Select(d => InspectionModes.Strictest(InspectionModes.Parse(d.Mode), request.ToolMode)).ToList();
        if (options.Value.PromptInjection.Enabled) modes.Add(options.Value.PromptInjection.Mode);
        return modes.Count == 0 ? InspectionMode.Block : modes.Max();
    }

    /// <summary>
    /// A content-free alert detail: tool and violation counts.
    /// </summary>
    private static string Describe(string toolName, InspectionReport report) =>
        $"tool {toolName}: " + string.Join(", ", report.ViolationCounts.Select(v => $"{v.Key}={v.Value}"));
}
