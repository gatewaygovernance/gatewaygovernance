using Platform.Controls.Model;
using Platform.Identity;

namespace LlmGateway.Pipeline.Controls;

/// <summary>
/// The LLM gateway's controls (ADR-0017 decision 10), each defaulting to <c>enforce</c>. Core invariants (credential
/// authentication, deny-by-default routing, fail-closed audit, content-free audit, provider credentials never exposed,
/// TLS to providers) are not controls and cannot be lowered.
/// </summary>
public static class LlmControls
{
    /// <summary>Controls file name and audit source.</summary>
    public const string Component = "llm-gateway";

    /// <summary>LG-06: model routing allowlist.</summary>
    public const string ModelRouting = "LG-06";

    /// <summary>LG-04: budgets.</summary>
    public const string Budgets = "LG-04";

    /// <summary>PL-02: workload identity required at high tiers.</summary>
    public const string WorkloadIdentity = "PL-02";

    /// <summary>PL-03: request and token rate ceilings.</summary>
    public const string RateCeilings = "PL-03";

    /// <summary>PL-04: prompt inspection.</summary>
    public const string PromptInspection = "PL-04";

    /// <summary>PL-05: completion inspection.</summary>
    public const string CompletionInspection = "PL-05";

    /// <summary>PL-06: refuse content the guardrail cannot inspect.</summary>
    public const string UninspectableContent = "PL-06";

    /// <summary>PL-07: detected data class must fit the model.</summary>
    public const string DataClassFit = "PL-07";

    /// <summary>PL-11: content safety on answers (GR-03).</summary>
    public const string ContentSafety = "PL-11";

    /// <summary>PL-08: refuse provider-hosted tools and provider-side state.</summary>
    public const string ProviderHostedFeatures = "PL-08";

    /// <summary>EB-02: workload tokens carry the required scopes.</summary>
    public const string TokenScopes = IdentityControls.TokenScopes;

    /// <summary>AS-01: the subject meets its persona's identity provider and assurance levels.</summary>
    public const string PersonaAssurance = IdentityControls.PersonaAssurance;

    /// <summary>PL-10: the person's authentication is no older than the agent's tier allows.</summary>
    public const string SessionLimit = IdentityControls.SessionLimit;

    /// <summary>HI-05: no sensitive data in token claims.</summary>
    public const string TokenClaimScreening = "HI-05";

    /// <summary>ID-01: regulated findings block outside production.</summary>
    public const string NonProductionRegulatedData = "ID-01";

    /// <summary>LG-06. <c>off</c> is refused, like the MCP gateway's MG-02; audit needs an exception or a shadow period.</summary>
    public static ControlDefinition ModelRoutingControl { get; } = new(ModelRouting, "Model routing allowlist", SupportsAudit: true, [ControlTargetKinds.Agents, ControlTargetKinds.Models])
    {
        AllowsOff = false,
        SupportsPolicyOverrides = true,
    };

    /// <summary>PL-02, with <see cref="WorkloadIdentitySettings"/>.</summary>
    public static ControlDefinition WorkloadIdentityControl { get; } = new(WorkloadIdentity, "Workload identity required at high tiers", SupportsAudit: true, [ControlTargetKinds.Agents]);

    /// <summary>PL-06, with <see cref="UninspectableContentSettings"/>.</summary>
    public static ControlDefinition UninspectableContentControl { get; } = new(UninspectableContent, "Refuse content the guardrail cannot inspect", SupportsAudit: true, [ControlTargetKinds.Models]);

    /// <summary>PL-08. No audit mode: a provider-hosted tool either runs outside the gateway's view or does not.</summary>
    public static ControlDefinition ProviderHostedFeaturesControl { get; } = new(ProviderHostedFeatures, "Refuse provider-hosted tools and provider-side state", SupportsAudit: false, [ControlTargetKinds.Models]);

    /// <summary>PL-04, with <see cref="Inspection.PromptInspectionSettings"/>. In audit, findings are flagged, not acted on.</summary>
    public static ControlDefinition PromptInspectionControl { get; } = new(PromptInspection, "Prompt inspection", SupportsAudit: true, [ControlTargetKinds.Agents, ControlTargetKinds.Models]);

    /// <summary>PL-05, with <see cref="Inspection.CompletionInspectionSettings"/>.</summary>
    public static ControlDefinition CompletionInspectionControl { get; } = new(CompletionInspection, "Completion inspection", SupportsAudit: true, [ControlTargetKinds.Agents, ControlTargetKinds.Models]);

    /// <summary>
    /// PL-11, with <see cref="Inspection.ContentSafetySettings"/>: an answer whose content-safety score reaches the
    /// threshold for the agent's tier and the caller's persona is withheld. In audit, it is recorded and released.
    /// </summary>
    public static ControlDefinition ContentSafetyControl { get; } = new(ContentSafety, "Content safety on answers", SupportsAudit: true, [ControlTargetKinds.Agents, ControlTargetKinds.Models]);

    /// <summary>PL-07: a prompt finding whose data classes do not fit the model blocks.</summary>
    public static ControlDefinition DataClassFitControl { get; } = new(DataClassFit, "Detected data class must fit the model", SupportsAudit: true, [ControlTargetKinds.Agents, ControlTargetKinds.Models]);

    /// <summary>ID-01: outside production, a finding from a regulated profile's packs blocks.</summary>
    public static ControlDefinition NonProductionRegulatedDataControl { get; } = new(NonProductionRegulatedData, "Regulated findings block outside production", SupportsAudit: true, [ControlTargetKinds.Agents]);

    /// <summary>LG-04, with <see cref="Budgets.BudgetSettings"/>; audit needs an exception or a shadow period.</summary>
    public static ControlDefinition BudgetsControl { get; } = new(Budgets, "Budgets (tokens per day, spend per month)", SupportsAudit: true, [ControlTargetKinds.Agents])
    {
        SupportsPolicyOverrides = true,
    };

    /// <summary>PL-03, with <see cref="Budgets.RateCeilingSettings"/>; audit needs an exception or a shadow period.</summary>
    public static ControlDefinition RateCeilingsControl { get; } = new(RateCeilings, "Request and token rate ceilings", SupportsAudit: true, [ControlTargetKinds.Agents, ControlTargetKinds.Models])
    {
        SupportsPolicyOverrides = true,
    };

    /// <summary>HI-05, with <see cref="TokenClaimSettings"/>.</summary>
    public static ControlDefinition TokenClaimScreeningControl { get; } = new(TokenClaimScreening, "No sensitive data in token claims", SupportsAudit: true, [ControlTargetKinds.Providers]);
}

/// <summary>
/// PL-02 settings.
/// </summary>
public sealed class WorkloadIdentitySettings
{
    /// <summary>Lowest risk tier that must use workload identity.</summary>
    public int MinimumTier { get; set; } = 3;
}

/// <summary>
/// PL-06 settings.
/// </summary>
public sealed class UninspectableContentSettings
{
    /// <summary>Non-text content types accepted component-wide even in <c>enforce</c>; none by default.</summary>
    public List<string> AllowedModalities { get; set; } = [];
}

/// <summary>
/// HI-05 settings, as in the MCP gateway.
/// </summary>
public sealed class TokenClaimSettings
{
    /// <summary>Packs screened when <see cref="Packs"/> is empty: every built-in pack, so no industry is favoured.</summary>
    public static IReadOnlyList<string> DefaultPacks { get; } = ["payment-card", "financial-account", "health-record", "common-pii", "government-id"];

    /// <summary>Findings ignored when <see cref="IgnoredFindings"/> is empty: contact details workforce tokens carry.</summary>
    public static IReadOnlyList<string> DefaultIgnoredFindings { get; } = ["email", "phone"];

    /// <summary>Detector packs run over claims; empty means <see cref="DefaultPacks"/>.</summary>
    public List<string> Packs { get; set; } = [];

    /// <summary>Finding kinds tolerated in claims; empty means <see cref="DefaultIgnoredFindings"/>.</summary>
    public List<string> IgnoredFindings { get; set; } = [];

    /// <summary>The packs in effect.</summary>
    public IReadOnlyList<string> EffectivePacks => Packs.Count > 0 ? Packs : DefaultPacks;

    /// <summary>The ignored findings in effect.</summary>
    public IReadOnlyList<string> EffectiveIgnoredFindings => IgnoredFindings.Count > 0 ? IgnoredFindings : DefaultIgnoredFindings;
}
