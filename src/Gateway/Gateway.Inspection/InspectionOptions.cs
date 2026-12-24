using Gateway.Core.Inspection;

namespace Gateway.Inspection;

/// <summary>
/// Response-path inspection settings, bound from <c>Inspection</c>. Which detector packs run, and in which mode, comes
/// from the compliance profiles in each agent's policy; these settings cover what profiles do not.
/// </summary>
public sealed class InspectionOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Inspection";

    /// <summary>Fraction of results inspected by sample-mode packs (0–1).</summary>
    public double SampleRate { get; set; } = 0.1;

    /// <summary>
    /// Largest amount of result text inspected. Larger results cannot be fully inspected and are treated as a violation
    /// under the strictest active mode (fail closed).
    /// </summary>
    public int MaxInspectedCharacters { get; set; } = 2_000_000;

    /// <summary>Prompt-injection scanning of results (industry-neutral, OWASP LLM01).</summary>
    public PromptInjectionOptions PromptInjection { get; set; } = new();

    /// <summary>External guardrail (D1) adapter; disabled unless an endpoint is set.</summary>
    public GuardrailOptions Guardrail { get; set; } = new();

    /// <summary>Additional detector packs defined by configuration.</summary>
    public List<CustomPackOptions> CustomPacks { get; set; } = [];

    /// <summary>Minimum inspection modes by risk tier and persona (ADR-0015 decision 3).</summary>
    public List<InspectionPolicyRule> Policy { get; set; } = [];

    /// <summary>Governed suppressions of false positives (ADR-0015 decision 4).</summary>
    public List<SuppressionOptions> Suppressions { get; set; } = [];

    /// <summary>
    /// Builds the detector catalog: the built-in packs plus <see cref="CustomPacks"/>.
    /// </summary>
    /// <returns>The catalog.</returns>
    public Platform.Guardrail.Detectors.DetectorCatalog DetectorCatalog() =>
        new(CustomPacks.Select(p => new Platform.Guardrail.Detectors.CustomPack(p.Id, p.Patterns)));

    /// <summary>Screening of token claims for sensitive data (token-claim-screening).</summary>
    public TokenClaimOptions TokenClaims { get; set; } = new();
}

/// <summary>
/// Token claim screening settings (token-claim-screening): tokens carrying sensitive data in any claim are refused.
/// </summary>
public sealed class TokenClaimOptions
{
    /// <summary>Packs screened when <see cref="Packs"/> is empty: every built-in pack, so no industry is favoured.</summary>
    public static IReadOnlyList<string> DefaultPacks { get; } = ["payment-card", "financial-account", "health-record", "common-pii", "government-id"];

    /// <summary>
    /// Findings ignored when <see cref="IgnoredFindings"/> is empty: contact details that workforce tokens carry as
    /// ordinary identity attributes.
    /// </summary>
    public static IReadOnlyList<string> DefaultIgnoredFindings { get; } = ["email", "phone"];

    /// <summary>Whether claims are screened (on by default).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Detector packs run over claims; empty means <see cref="DefaultPacks"/>. Custom packs may be named.</summary>
    public List<string> Packs { get; set; } = [];

    /// <summary>Finding kinds tolerated in claims; empty means <see cref="DefaultIgnoredFindings"/>.</summary>
    public List<string> IgnoredFindings { get; set; } = [];

    /// <summary>The packs in effect.</summary>
    public IReadOnlyList<string> EffectivePacks => Packs.Count > 0 ? Packs : DefaultPacks;

    /// <summary>The ignored findings in effect.</summary>
    public IReadOnlyList<string> EffectiveIgnoredFindings => IgnoredFindings.Count > 0 ? IgnoredFindings : DefaultIgnoredFindings;
}

/// <summary>
/// Prompt-injection scanning settings.
/// </summary>
public sealed class PromptInjectionOptions
{
    /// <summary>Whether results are scanned.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Mode applied to a suspicious result.</summary>
    public InspectionMode Mode { get; set; } = InspectionMode.Block;

    /// <summary>Score at which a result is suspicious (lower is more sensitive).</summary>
    public int Threshold { get; set; } = Platform.Security.Injection.PromptInjectionScanner.DefaultThreshold;
}

/// <summary>
/// External guardrail settings. The guardrail receives result text, so the endpoint must be HTTPS and inside the trust
/// boundary.
/// </summary>
public sealed class GuardrailOptions
{
    /// <summary>Guardrail endpoint; unset disables the adapter.</summary>
    public string? Endpoint { get; set; }

    /// <summary>
    /// Token scope for the guardrail's audience (e.g. <c>api://mcp-guardrail/.default</c>); required with
    /// <see cref="Endpoint"/>, since the guardrail accepts only callers with the <c>Guardrail.Inspect</c> role.
    /// </summary>
    public string? Scope { get; set; }

    /// <summary>Per-call timeout.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Mode applied to guardrail violations and to guardrail failures or timeouts.</summary>
    public InspectionMode Mode { get; set; } = InspectionMode.Block;
}

/// <summary>
/// A configuration-defined detector pack.
/// </summary>
public sealed class CustomPackOptions
{
    /// <summary>Pack id referenced by compliance profiles.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Finding kind to regular expression (use a <c>value</c> group to report only part of a match).</summary>
    public Dictionary<string, string> Patterns { get; set; } = [];
}
