using LlmGateway.Pipeline.Controls;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Guardrail.Safety;
using Platform.Policy;

namespace LlmGateway.Pipeline.Inspection;

/// <summary>
/// content-safety settings (content safety on answers, GR-03 and GR-F03).
/// </summary>
public sealed class ContentSafetySettings : IValidatedSettings
{
    /// <summary>Categories scored; <c>null</c> means every built-in category.</summary>
    public List<string>? Categories { get; set; }

    /// <summary>Threshold table; <c>null</c> means <see cref="SafetyThresholds.Defaults"/>. A configured table replaces the defaults.</summary>
    public List<SafetyThresholdRow>? Thresholds { get; set; }

    /// <summary>The categories in force.</summary>
    public IReadOnlyList<string> EffectiveCategories => Categories ?? ContentSafety.Categories;

    /// <summary>The thresholds in force.</summary>
    public SafetyThresholds EffectiveThresholds => new(Thresholds ?? SafetyThresholds.Defaults);

    /// <inheritdoc />
    public IEnumerable<string> Validate()
    {
        if (Categories is { Count: 0 }) yield return "categories is empty; set content-safety to off with a justification instead.";
        if (EffectiveCategories.Any(string.IsNullOrWhiteSpace)) yield return "categories has an empty entry.";
        if (Thresholds is { Count: 0 }) yield return "thresholds is empty; omit it for the defaults or set content-safety to off with a justification.";
        foreach (var error in SafetyThresholds.Validate(Thresholds ?? [], EffectiveCategories)) yield return error;
    }
}

/// <summary>
/// What content safety does on one call.
/// </summary>
/// <param name="Mode">content-safety mode for the call.</param>
/// <param name="Categories">Categories to score: those with a threshold for the call.</param>
/// <param name="Thresholds">Threshold per category.</param>
public sealed record ContentSafetyCheck(ControlMode Mode, IReadOnlyList<string> Categories, IReadOnlyDictionary<string, double> Thresholds)
{
    /// <summary>
    /// Returns whether a content-safety finding's score reaches its category's threshold. A finding without a score
    /// reaches it, so a guardrail that omits scores fails closed.
    /// </summary>
    /// <param name="category">Category.</param>
    /// <param name="score">Score.</param>
    /// <returns><c>true</c> when the answer must be withheld.</returns>
    public bool Reaches(string category, double? score) =>
        Thresholds.TryGetValue(category, out var threshold) && (score is not { } value || value >= threshold);
}

/// <summary>
/// Resolves content-safety for a call: its mode for the agent and the model, and each category's threshold for the agent's
/// tier and the caller's persona and audience. A persona the policy does not describe is treated as external, the
/// stricter audience; calls without a person (<see cref="LlmCaller.SystemPersona"/>) are internal.
/// </summary>
/// <param name="controls">The gateway's controls.</param>
/// <param name="clock">Clock.</param>
public sealed class ContentSafetyPolicy(IControls controls, TimeProvider clock)
{
    /// <summary>
    /// Returns the check for a call.
    /// </summary>
    /// <param name="context">Call context, with policy and route resolved.</param>
    /// <returns>The check, or <c>null</c> when content-safety is off for the call or no category has a threshold.</returns>
    public ContentSafetyCheck? For(LlmContext context)
    {
        var mode = controls.ModeForCall(context, LlmControls.ContentSafety, clock.GetUtcNow());
        if (mode == ControlMode.Off) return null;

        var settings = controls.SettingsFor<ContentSafetySettings>(LlmControls.ContentSafety) ?? new ContentSafetySettings();
        var thresholds = settings.EffectiveThresholds;
        var policy = context.RequiredPolicy;
        var persona = context.RequiredCaller.Persona;
        var audience = Audience(policy, persona);
        var applying = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var category in settings.EffectiveCategories)
        {
            if (thresholds.For(policy.RiskTier, audience, persona, category) is { } threshold) applying[category] = threshold;
        }

        return applying.Count == 0 ? null : new ContentSafetyCheck(mode, [.. applying.Keys], applying);
    }

    /// <summary>
    /// The audience of the caller's persona.
    /// </summary>
    private static string Audience(EffectivePolicyDto policy, string persona) =>
        persona == LlmCaller.SystemPersona
            ? SafetyThresholds.Internal
            : policy.Personas?.FirstOrDefault(p => p.Id == persona)?.Audience ?? SafetyThresholds.External;
}
