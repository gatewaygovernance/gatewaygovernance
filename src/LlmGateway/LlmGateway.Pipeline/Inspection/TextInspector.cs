using LlmGateway.Pipeline.Controls;
using LlmGateway.Pipeline.Errors;
using LlmGateway.Pipeline.Telemetry;
using Microsoft.Extensions.Options;
using Platform.Alerts;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Guardrail;
using Platform.Guardrail.Contract;
using Platform.Guardrail.Safety;
using Platform.Policy;
using Platform.Policy.Client;

namespace LlmGateway.Pipeline.Inspection;

/// <summary>
/// Inspection hooks (ADR-0017 decision 7).
/// </summary>
public static class InspectionHooks
{
    /// <summary>Prompt inspection (prompt-inspection).</summary>
    public const string Prompt = "llm.prompt";

    /// <summary>Completion inspection (completion-inspection).</summary>
    public const string Completion = "llm.completion";
}

/// <summary>
/// One piece of text to inspect.
/// </summary>
/// <param name="Index">Segment index.</param>
/// <param name="Text">Text.</param>
/// <param name="ScanInjection">Whether prompt injection is looked for here (user and tool messages, tool definitions).</param>
/// <param name="Uninspectable">Whether the text could not be read as what it claims to be (tool-call arguments that are not JSON): it is inspected as text and also counts as an inspection that could not run.</param>
public sealed record InspectedSegment(int Index, string Text, bool ScanInjection = false, bool Uninspectable = false);

/// <summary>
/// A span to redact.
/// </summary>
/// <param name="Segment">Segment index.</param>
/// <param name="Start">Start offset.</param>
/// <param name="Length">Length.</param>
/// <param name="Kind">Finding kind, shown in the replacement.</param>
public sealed record RedactionSpan(int Segment, int Start, int Length, string Kind);

/// <summary>
/// What inspection decided.
/// </summary>
/// <param name="Redactions">Spans to redact before the text moves on.</param>
/// <param name="Block">The refusal, when the text must not move on.</param>
public sealed record InspectionDecision(IReadOnlyList<RedactionSpan> Redactions, LlmRejection? Block)
{
    /// <summary>Nothing to do.</summary>
    public static InspectionDecision Pass { get; } = new([], null);
}

/// <summary>
/// Runs the guardrail over text for one hook and decides per finding. The mode of a sensitive-data finding is the
/// strictest of the control's setting, the active profiles' mode for its pack and the <c>Inspection:Policy</c> floor
/// for the agent's tier and persona; agents can only raise it. On prompts, a finding whose mapped data classes do not
/// all fit the model blocks (data-model-fit). Outside production, a finding from a pack the active profiles regulate blocks
/// (nonprod-data), and so does one on a call without a subject token (the <c>system</c> persona, resolved question 3).
/// Suppressions clear findings for one model, never a prompt-injection block. An unavailable guardrail is a finding: it
/// blocks where any finding could have redacted or blocked (the strictest of the setting, the profiles' modes and the
/// policy floors), and always where injection scanning, data-model-fit, nonprod-data or the <c>system</c> rule applied, because text
/// that was not inspected cannot be redacted. A finding the caller cannot redact where it lies blocks instead.
/// On completions, content safety (content-safety) runs in the same guardrail call: a category whose score reaches the threshold
/// for the agent's tier and the caller's persona withholds the answer, and an unavailable guardrail withholds it too.
/// content-safety has its own mode, so it runs even where completion-inspection is off, and each control's audit mode records without acting.
/// </summary>
/// <param name="guardrail">Guardrail.</param>
/// <param name="controls">The gateway's controls.</param>
/// <param name="options">Inspection options.</param>
/// <param name="gateway">Gateway options.</param>
/// <param name="alerts">Sponsor alerts (a block is critical).</param>
/// <param name="contentSafety">content-safety resolution.</param>
/// <param name="clock">Clock.</param>
public sealed class TextInspector(
    IGuardrailClient guardrail,
    IControls controls,
    IOptions<LlmInspectionOptions> options,
    IOptions<LlmGatewayOptions> gateway,
    ISponsorAlertPublisher alerts,
    ContentSafetyPolicy contentSafety,
    TimeProvider clock)
{
    private const string Unavailable = "guardrail-unavailable";

    /// <summary>
    /// Returns whether nothing inspects a hook for the call: its control is off, and for completions content-safety too.
    /// </summary>
    /// <param name="context">Call context, with policy and route resolved.</param>
    /// <param name="hook">Hook.</param>
    /// <returns><c>true</c> when the hook does not run.</returns>
    public bool IsOff(LlmContext context, string hook) =>
        HookMode(context, hook) == ControlMode.Off && (hook != InspectionHooks.Completion || contentSafety.For(context) is null);

    /// <summary>
    /// Inspects text and records the outcome on the call.
    /// </summary>
    /// <param name="context">Call context, with policy and route resolved.</param>
    /// <param name="hook">Hook (see <see cref="InspectionHooks"/>).</param>
    /// <param name="segments">Text.</param>
    /// <param name="actOn">Findings to count and act on now; others are ignored (a streamed window acts only on what it releases). An inspection that could not run is always acted on.</param>
    /// <param name="unredactable">Findings that cannot be redacted where they lie (already released, or in a name); redacting one blocks instead.</param>
    /// <returns>The decision.</returns>
    public async Task<InspectionDecision> InspectAsync(
        LlmContext context,
        string hook,
        IReadOnlyList<InspectedSegment> segments,
        Func<GuardrailFindingV1, bool>? actOn = null,
        Func<GuardrailFindingV1, bool>? unredactable = null)
    {
        var controlMode = HookMode(context, hook);
        var safety = hook == InspectionHooks.Completion ? contentSafety.For(context) : null;
        if ((controlMode == ControlMode.Off && safety is null) || segments.Count == 0) return InspectionDecision.Pass;

        var policy = context.RequiredPolicy;
        var (settingMode, packs, scanInjection, injectionMode) = controlMode == ControlMode.Off
            ? (InspectionMode.Sample, (IReadOnlyList<string>)[], false, InspectionMode.Block)
            : Settings(hook, policy.Compliance);
        var findings = (await RunAsync(context, hook, segments, packs, scanInjection, safety?.Categories)).Where(f => f.Kind == Unavailable || (actOn?.Invoke(f) ?? true)).ToList();
        var injectionRequired = scanInjection && segments.Any(s => s.ScanInjection);
        var decisions = new List<FindingDecision>();
        foreach (var finding in findings)
        {
            var made = Decide(context, hook, finding, controlMode, settingMode, injectionMode, injectionRequired, safety)
                .Select(d => d.Mode == InspectionMode.Redact && unredactable?.Invoke(finding) == true ? d with { Mode = InspectionMode.Block } : d)
                .ToList();
            if (made.Count == 0) continue;
            var key = $"{hook}:{finding.Source}/{finding.Kind}";
            context.InspectionViolations[key] = context.InspectionViolations.GetValueOrDefault(key) + 1;
            decisions.AddRange(made);
        }

        foreach (var audited in decisions.Where(d => d.ControlMode == ControlMode.Audit && d.Mode >= InspectionMode.Redact))
        {
            context.RecordAuditFinding(audited.ControlId, audited.ControlId == LlmControls.ContentSafety ? audited.Reason : BlockedReason(hook));
        }

        var acting = decisions.Where(d => d.ControlMode == ControlMode.Enforce).ToList();
        if (acting.Where(d => d.Mode == InspectionMode.Block).Select(d => d.Reason).FirstOrDefault() is { } reason)
        {
            Outcome(context, "blocked");
            LlmTelemetry.GuardrailBlocks.Add(1, new("agent", policy.ExternalKey), new("model", context.Route?.ModelKey), new("hook", hook));
            await alerts.PublishAsync(
                SponsorAlert.For(policy, $"{hook.Replace('.', '_')}_blocked", AlertSeverity.Critical, $"{hook} inspection blocked a call ({reason}).", context.TraceId, clock.GetUtcNow()),
                CancellationToken.None);
            return new InspectionDecision([], LlmRejection.Forbidden(reason, reason == LlmReasons.ContentUnsafe
                ? "The answer was withheld by content-safety filtering."
                : hook == InspectionHooks.Prompt
                    ? "The request was refused by prompt inspection."
                    : "The answer was withheld by completion inspection."));
        }

        var redactions = acting.Where(d => d.Mode == InspectionMode.Redact).Select(d => new RedactionSpan(d.Finding.Segment, d.Finding.Start, d.Finding.Length, d.Finding.Kind)).ToList();
        context.RedactedSpans += redactions.Count;
        Outcome(context, redactions.Count > 0 ? "redacted" : decisions.Count > 0 ? "flagged" : "passed");
        return new InspectionDecision(redactions, null);
    }

    /// <summary>
    /// Applies redactions to one segment's text, replacing each span with <c>[REDACTED:&lt;kind&gt;]</c>.
    /// </summary>
    /// <param name="text">Text.</param>
    /// <param name="spans">Spans of this segment.</param>
    /// <returns>The redacted text.</returns>
    public static string Redact(string text, IEnumerable<RedactionSpan> spans)
    {
        var ordered = spans.Where(s => s.Length > 0 && s.Start >= 0 && s.Start < text.Length).OrderBy(s => s.Start).ToList();
        if (ordered.Count == 0) return text;

        var builder = new System.Text.StringBuilder(text.Length);
        var position = 0;
        foreach (var span in ordered)
        {
            var end = Math.Min(text.Length, span.Start + span.Length);
            if (end <= position) continue;
            builder.Append(text, position, Math.Max(0, span.Start - position));
            builder.Append("[REDACTED:").Append(span.Kind).Append(']');
            position = end;
        }

        return builder.Append(text, position, text.Length - position).ToString();
    }

    /// <summary>
    /// Runs the guardrail, turning a failure or an oversized text into an <c>guardrail-unavailable</c> finding.
    /// </summary>
    private async Task<IReadOnlyList<GuardrailFindingV1>> RunAsync(LlmContext context, string hook, IReadOnlyList<InspectedSegment> segments, IReadOnlyList<string> packs, bool scanInjection, IReadOnlyList<string>? safetyCategories)
    {
        if (segments.Sum(s => (long)s.Text.Length) > options.Value.MaxInspectedCharacters) return [UnavailableFinding(segments[0].Index)];

        var policy = context.RequiredPolicy;
        var request = new GuardrailRequestV1(
            context.TraceId,
            [.. segments.Select(s => new GuardrailSegmentV1(s.Index, s.Text))],
            new GuardrailContextV1(policy.ExternalKey, context.RequiredCaller.Persona, RiskTier: policy.RiskTier, Hook: hook, Model: context.Route?.ModelKey),
            packs,
            scanInjection && segments.Any(s => s.ScanInjection),
            safetyCategories);
        try
        {
            var verdict = await guardrail.InspectAsync(request, context.Http.RequestAborted);
            var injectable = segments.Where(s => s.ScanInjection).Select(s => s.Index).ToHashSet();
            return
            [
                .. verdict.Findings.Where(f => f.Source != GuardrailEngine.InjectionSource || injectable.Contains(f.Segment)),
                .. segments.Where(s => s.Uninspectable).Select(s => UnavailableFinding(s.Index)),
            ];
        }
        catch (GuardrailUnavailableException)
        {
            return [UnavailableFinding(segments[0].Index)];
        }
    }

    /// <summary>
    /// Decides one finding under each control that acts on it: the hook's control (prompt-inspection or completion-inspection) for sensitive data and
    /// injection, content-safety for content safety, and both for an inspection that could not run. A content-safety finding below
    /// its threshold yields nothing.
    /// </summary>
    private IEnumerable<FindingDecision> Decide(
        LlmContext context, string hook, GuardrailFindingV1 finding, ControlMode hookMode, InspectionMode settingMode, InspectionMode injectionMode, bool injectionRequired, ContentSafetyCheck? safety)
    {
        if (finding.Kind == Unavailable)
        {
            if (hookMode != ControlMode.Off) yield return new(finding, UnavailableMode(context, hook, settingMode, injectionRequired), BlockedReason(hook), ControlId(hook), hookMode);
            if (safety is not null) yield return new(finding, InspectionMode.Block, BlockedReason(hook), LlmControls.ContentSafety, safety.Mode);
            yield break;
        }

        if (finding.Source == ContentSafety.Source)
        {
            if (safety?.Reaches(finding.Kind, finding.Score) == true) yield return new(finding, InspectionMode.Block, LlmReasons.ContentUnsafe, LlmControls.ContentSafety, safety.Mode);
            yield break;
        }

        if (hookMode == ControlMode.Off) yield break;
        var (mode, reason) = DecideInspection(context, hook, finding, settingMode, injectionMode);
        yield return new(finding, mode, reason, ControlId(hook), hookMode);
    }

    /// <summary>
    /// Decides a sensitive-data or injection finding's mode and refusal reason.
    /// </summary>
    private (InspectionMode Mode, string Reason) DecideInspection(LlmContext context, string hook, GuardrailFindingV1 finding, InspectionMode settingMode, InspectionMode injectionMode)
    {
        var policy = context.RequiredPolicy;
        var blocked = BlockedReason(hook);
        if (finding.Source == GuardrailEngine.InjectionSource) return (injectionMode, blocked);
        if (Suppressed(context, finding.Kind)) return (InspectionMode.Sample, blocked);

        var rule = policy.Compliance?.Detectors.FirstOrDefault(d => d.Pack == finding.Source);
        var mode = InspectionModes.Strictest(settingMode, rule is null ? null : InspectionModes.Parse(rule.Mode));
        mode = InspectionModes.Strictest(mode, Floor(policy.RiskTier, context.RequiredCaller.Persona));
        mode = InspectionModes.Strictest(mode, ServiceAction(finding));

        if (rule is not null && !gateway.Value.IsProduction && policy.Compliance?.RegulatedCategories is { Count: > 0 }
            && RuleMode(context, LlmControls.NonProductionRegulatedData) is var regulated && regulated != ControlMode.Off)
        {
            if (regulated == ControlMode.Enforce) return (InspectionMode.Block, LlmReasons.RegulatedDataOutsideProduction);
            context.RecordAuditFinding(LlmControls.NonProductionRegulatedData, LlmReasons.RegulatedDataOutsideProduction);
        }

        if (rule is not null && WithoutSubject(context)) return (InspectionMode.Block, LlmReasons.RegulatedDataWithoutSubject);

        if (hook == InspectionHooks.Prompt && rule is not null && !FitsModel(context, rule, finding.Kind)
            && RuleMode(context, LlmControls.DataClassFit) is var fit && fit != ControlMode.Off)
        {
            if (fit == ControlMode.Enforce) return (InspectionMode.Block, LlmReasons.DataClassMismatch);
            context.RecordAuditFinding(LlmControls.DataClassFit, LlmReasons.DataClassMismatch);
        }

        return (mode, blocked);
    }

    /// <summary>
    /// The mode of an inspection that could not run: block where any finding could have redacted or blocked, or where a
    /// rule that blocks whatever the mode (injection scanning, data-model-fit, nonprod-data, the <c>system</c> rule) applied; otherwise
    /// flag.
    /// </summary>
    private InspectionMode UnavailableMode(LlmContext context, string hook, InspectionMode settingMode, bool injectionRequired)
    {
        var policy = context.RequiredPolicy;
        var rules = policy.Compliance?.Detectors ?? [];
        var mode = rules.Aggregate(settingMode, (strictest, rule) => InspectionModes.Strictest(strictest, InspectionModes.Parse(rule.Mode)));
        mode = InspectionModes.Strictest(mode, Floor(policy.RiskTier, context.RequiredCaller.Persona));
        var alwaysBlocks = injectionRequired
                           || (rules.Count > 0 && hook == InspectionHooks.Prompt && RuleMode(context, LlmControls.DataClassFit) == ControlMode.Enforce)
                           || (rules.Count > 0 && !gateway.Value.IsProduction && policy.Compliance?.RegulatedCategories is { Count: > 0 }
                               && RuleMode(context, LlmControls.NonProductionRegulatedData) == ControlMode.Enforce)
                           || (rules.Count > 0 && WithoutSubject(context));
        return alwaysBlocks || mode >= InspectionMode.Redact ? InspectionMode.Block : InspectionMode.Flag;
    }

    /// <summary>
    /// Resolved question 3: whether the call has no subject token (the <c>system</c> persona) while the active profiles
    /// regulate data. Such a call is autonomous, so any finding from a profile's pack blocks rather than reaching a model
    /// on behalf of nobody.
    /// </summary>
    private static bool WithoutSubject(LlmContext context) =>
        context.RequiredCaller.Persona == LlmCaller.SystemPersona && context.RequiredPolicy.Compliance?.RegulatedCategories is { Count: > 0 };

    /// <summary>
    /// data-model-fit: whether the data classes a finding reveals are all among the model's. An unmapped kind does not fit.
    /// </summary>
    private static bool FitsModel(LlmContext context, DetectorRuleDto rule, string kind) =>
        rule.Findings.TryGetValue(kind, out var classes) && classes.Count > 0
        && context.Route?.Allowed?.DataClasses is { } modelClasses
        && classes.All(c => modelClasses.Contains(c, StringComparer.Ordinal));

    /// <summary>
    /// Returns whether an active suppression covers a finding kind for the routed model.
    /// </summary>
    private bool Suppressed(LlmContext context, string kind)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        return options.Value.Suppressions.Any(s => s.Kind == kind && s.Model == context.Route?.ModelKey && s.Expires >= today);
    }

    /// <summary>
    /// The policy floor for a tier and persona. An agent without a tier is treated as the highest tier.
    /// </summary>
    private InspectionMode? Floor(int? tier, string persona)
    {
        var matching = options.Value.Policy.Where(r => (tier ?? 4) >= r.Tier && (r.Persona is null || r.Persona == persona)).Select(r => r.Mode).ToList();
        return matching.Count == 0 ? null : matching.Max();
    }

    /// <summary>
    /// The action a guardrail service asked for, which can only raise the mode.
    /// </summary>
    private static InspectionMode? ServiceAction(GuardrailFindingV1 finding) =>
        Enum.TryParse<InspectionMode>(finding.Action, ignoreCase: true, out var action) && Enum.IsDefined(action) ? action : null;

    /// <summary>
    /// A hook's settings, with the active profiles' packs added to the configured or default packs.
    /// </summary>
    private (InspectionMode Mode, IReadOnlyList<string> Packs, bool ScanInjection, InspectionMode InjectionMode) Settings(string hook, ComplianceSettingsDto? compliance)
    {
        var profilePacks = compliance?.Detectors.Select(d => d.Pack) ?? [];
        if (hook == InspectionHooks.Prompt)
        {
            var prompt = controls.SettingsFor<PromptInspectionSettings>(LlmControls.PromptInspection) ?? new PromptInspectionSettings();
            return (InspectionModes.Parse(prompt.Mode), Packs(prompt.Packs, profilePacks), prompt.ScanInjection, InspectionModes.Parse(prompt.InjectionMode));
        }

        var completion = controls.SettingsFor<CompletionInspectionSettings>(LlmControls.CompletionInspection) ?? new CompletionInspectionSettings();
        return (InspectionModes.Parse(completion.Mode), Packs(completion.Packs, profilePacks), false, InspectionMode.Block);
    }

    /// <summary>
    /// The packs to run.
    /// </summary>
    private static IReadOnlyList<string> Packs(IReadOnlyList<string> configured, IEnumerable<string> profile) =>
        [.. (configured.Count > 0 ? configured : InspectionDefaults.Packs).Concat(profile).Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// The hook control's mode for the agent and the model: a justified lowering on either target applies.
    /// </summary>
    private ControlMode HookMode(LlmContext context, string hook) => RuleMode(context, ControlId(hook));

    /// <summary>
    /// A control's mode for the agent (with shadow periods and registry floors) and the routed model.
    /// </summary>
    private ControlMode RuleMode(LlmContext context, string controlId) => controls.ModeForCall(context, controlId, clock.GetUtcNow());

    /// <summary>
    /// The control behind a hook.
    /// </summary>
    private static string ControlId(string hook) => hook == InspectionHooks.Prompt ? LlmControls.PromptInspection : LlmControls.CompletionInspection;

    /// <summary>
    /// The refusal reason of a hook.
    /// </summary>
    private static string BlockedReason(string hook) => hook == InspectionHooks.Prompt ? LlmReasons.PromptBlocked : LlmReasons.CompletionBlocked;

    /// <summary>
    /// The finding that stands for an inspection that could not run.
    /// </summary>
    private static GuardrailFindingV1 UnavailableFinding(int segment) => new("inspector", Unavailable, segment, 0, 0, "block");

    /// <summary>
    /// One finding decided under one control.
    /// </summary>
    /// <param name="Finding">Finding.</param>
    /// <param name="Mode">Mode.</param>
    /// <param name="Reason">Refusal reason.</param>
    /// <param name="ControlId">Control that decided.</param>
    /// <param name="ControlMode">That control's mode for the call: only <c>enforce</c> acts.</param>
    private sealed record FindingDecision(GuardrailFindingV1 Finding, InspectionMode Mode, string Reason, string ControlId, ControlMode ControlMode);

    /// <summary>
    /// Records the strictest outcome seen on the call.
    /// </summary>
    private static void Outcome(LlmContext context, string outcome)
    {
        string[] order = ["passed", "flagged", "redacted", "blocked"];
        if (context.InspectionOutcome is null || Array.IndexOf(order, outcome) > Array.IndexOf(order, context.InspectionOutcome)) context.InspectionOutcome = outcome;
    }
}
