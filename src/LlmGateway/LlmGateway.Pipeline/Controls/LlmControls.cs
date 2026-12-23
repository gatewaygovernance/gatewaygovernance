using Platform.Controls.Catalog;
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

    /// <summary>contract-authorization: model routing allowlist.</summary>
    public const string ModelRouting = ControlKeys.ContractAuthorization;

    /// <summary>budgets: token and spend limits.</summary>
    public const string Budgets = ControlKeys.Budgets;

    /// <summary>workload-identity: required at high tiers.</summary>
    public const string WorkloadIdentity = ControlKeys.WorkloadIdentity;

    /// <summary>rate-limits: request and token rate ceilings.</summary>
    public const string RateCeilings = ControlKeys.RateLimits;

    /// <summary>prompt-inspection: prompts are inspected.</summary>
    public const string PromptInspection = ControlKeys.PromptInspection;

    /// <summary>completion-inspection: answers are inspected.</summary>
    public const string CompletionInspection = ControlKeys.CompletionInspection;

    /// <summary>uninspectable-content: refuse content the guardrail cannot inspect.</summary>
    public const string UninspectableContent = ControlKeys.UninspectableContent;

    /// <summary>data-model-fit: detected data class must fit the model.</summary>
    public const string DataClassFit = ControlKeys.DataModelFit;

    /// <summary>content-safety: harmful answers are withheld (GR-03).</summary>
    public const string ContentSafety = ControlKeys.ContentSafety;

    /// <summary>provider-hosted-features: refuse provider-hosted tools and provider-side state.</summary>
    public const string ProviderHostedFeatures = ControlKeys.ProviderHostedFeatures;

    /// <summary>token-scopes: workload tokens carry the required scopes.</summary>
    public const string TokenScopes = IdentityControls.TokenScopes;

    /// <summary>persona-assurance: the subject meets its persona's identity provider and assurance levels.</summary>
    public const string PersonaAssurance = IdentityControls.PersonaAssurance;

    /// <summary>session-limit: the person's authentication is no older than the agent's tier allows.</summary>
    public const string SessionLimit = IdentityControls.SessionLimit;

    /// <summary>token-claim-screening: no sensitive data in token claims.</summary>
    public const string TokenClaimScreening = ControlKeys.TokenClaimScreening;

    /// <summary>nonprod-data: regulated findings block outside production.</summary>
    public const string NonProductionRegulatedData = ControlKeys.NonProductionData;

    /// <summary>contract-authorization for models. <c>off</c> is refused, as at the MCP gateway; audit needs an exception or a shadow period.</summary>
    public static ControlDefinition ModelRoutingControl { get; } = new(ModelRouting, "Model routing allowlist", SupportsAudit: true, [ControlTargetKinds.Agents, ControlTargetKinds.Models])
    {
        AllowsOff = false,
        SupportsPolicyOverrides = true,
    };

    /// <summary>workload-identity, with <see cref="WorkloadIdentitySettings"/>.</summary>
    public static ControlDefinition WorkloadIdentityControl { get; } = new(WorkloadIdentity, "Workload identity required at high tiers", SupportsAudit: true, [ControlTargetKinds.Agents]);

    /// <summary>uninspectable-content, with <see cref="UninspectableContentSettings"/>.</summary>
    public static ControlDefinition UninspectableContentControl { get; } = new(UninspectableContent, "Refuse content the guardrail cannot inspect", SupportsAudit: true, [ControlTargetKinds.Models]);

    /// <summary>provider-hosted-features. No audit mode: a provider-hosted tool either runs outside the gateway's view or does not.</summary>
    public static ControlDefinition ProviderHostedFeaturesControl { get; } = new(ProviderHostedFeatures, "Refuse provider-hosted tools and provider-side state", SupportsAudit: false, [ControlTargetKinds.Models]);

    /// <summary>prompt-inspection, with <see cref="Inspection.PromptInspectionSettings"/>. In audit, findings are flagged, not acted on.</summary>
    public static ControlDefinition PromptInspectionControl { get; } = new(PromptInspection, "Prompt inspection", SupportsAudit: true, [ControlTargetKinds.Agents, ControlTargetKinds.Models]);

    /// <summary>completion-inspection, with <see cref="Inspection.CompletionInspectionSettings"/>.</summary>
    public static ControlDefinition CompletionInspectionControl { get; } = new(CompletionInspection, "Completion inspection", SupportsAudit: true, [ControlTargetKinds.Agents, ControlTargetKinds.Models]);

    /// <summary>
    /// content-safety, with <see cref="Inspection.ContentSafetySettings"/>: an answer whose content-safety score reaches the
    /// threshold for the agent's tier and the caller's persona is withheld. In audit, it is recorded and released.
    /// </summary>
    public static ControlDefinition ContentSafetyControl { get; } = new(ContentSafety, "Content safety on answers", SupportsAudit: true, [ControlTargetKinds.Agents, ControlTargetKinds.Models]);

    /// <summary>data-model-fit: a prompt finding whose data classes do not fit the model blocks.</summary>
    public static ControlDefinition DataClassFitControl { get; } = new(DataClassFit, "Detected data class must fit the model", SupportsAudit: true, [ControlTargetKinds.Agents, ControlTargetKinds.Models]);

    /// <summary>nonprod-data: outside production, a finding from a regulated profile's packs blocks.</summary>
    public static ControlDefinition NonProductionRegulatedDataControl { get; } = new(NonProductionRegulatedData, "Regulated findings block outside production", SupportsAudit: true, [ControlTargetKinds.Agents]);

    /// <summary>budgets, with <see cref="Budgets.BudgetSettings"/>; audit needs an exception or a shadow period.</summary>
    public static ControlDefinition BudgetsControl { get; } = new(Budgets, "Budgets (tokens per day, spend per month)", SupportsAudit: true, [ControlTargetKinds.Agents])
    {
        SupportsPolicyOverrides = true,
    };

    /// <summary>rate-limits, with <see cref="Budgets.RateCeilingSettings"/>; audit needs an exception or a shadow period.</summary>
    public static ControlDefinition RateCeilingsControl { get; } = new(RateCeilings, "Request and token rate ceilings", SupportsAudit: true, [ControlTargetKinds.Agents, ControlTargetKinds.Models])
    {
        SupportsPolicyOverrides = true,
    };

    /// <summary>token-claim-screening, with <see cref="TokenClaimSettings"/>.</summary>
    public static ControlDefinition TokenClaimScreeningControl { get; } = new(TokenClaimScreening, "No sensitive data in token claims", SupportsAudit: true, [ControlTargetKinds.Providers]);
}

/// <summary>
/// workload-identity settings.
/// </summary>
public sealed class WorkloadIdentitySettings
{
    /// <summary>Lowest risk tier that must use workload identity.</summary>
    public int MinimumTier { get; set; } = 3;
}

/// <summary>
/// uninspectable-content settings.
/// </summary>
public sealed class UninspectableContentSettings
{
    /// <summary>Non-text content types accepted component-wide even in <c>enforce</c>; none by default.</summary>
    public List<string> AllowedModalities { get; set; } = [];
}

/// <summary>
/// token-claim-screening settings, as in the MCP gateway.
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
