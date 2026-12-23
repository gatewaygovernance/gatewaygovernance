namespace Registry.Domain.Compliance;

/// <summary>
/// The vocabulary and rules one regulatory regime contributes to the platform. Loaded from version-controlled configuration;
/// several profiles can be active at once and are combined by <see cref="ComplianceComposer"/>.
/// </summary>
/// <param name="Id">Profile identifier, e.g. <c>hipaa</c> or <c>pci-dss</c>.</param>
/// <param name="Name">Display name.</param>
/// <param name="Version">Monotonic profile version.</param>
/// <param name="DataCategories">Sensitive data categories defined by the regime.</param>
/// <param name="DataClasses">Data classes defined by the regime.</param>
/// <param name="Personas">Subject personas recognized by the regime.</param>
/// <param name="VendorAgreementTypes">Vendor agreement types defined by the regime.</param>
/// <param name="Retention">Audit retention requirement.</param>
/// <param name="RiskTierRules">Approval rules per risk tier.</param>
/// <param name="Detectors">Detector packs the gateway must run.</param>
/// <param name="BreakGlass">Emergency access constraints, or <c>null</c> when the regime defines none.</param>
/// <param name="AuditRequiredFields">Fields every gateway audit event must carry.</param>
/// <param name="ControlCitations">Requirement id to regulatory citations, used for evidence reporting.</param>
/// <param name="AssuranceRequirements">Minimum persona assurance (NIST SP 800-63) per regulated category (ADR-0012).</param>
/// <param name="RiskAxes">Risk axis scoring (ADR-0012 decision 4); <c>null</c> keeps the platform defaults.</param>
/// <param name="TierControls">Control floors per risk tier (ADR-0012 decision 6).</param>
/// <param name="Lifecycle">Expiry, recertification and grace periods (ADR-0012 decision 7); <c>null</c> keeps the platform defaults.</param>
/// <param name="ContentCapture">Whether telemetry may ever capture model prompts and completions under the regime
/// (<c>permitted</c> or <c>forbidden</c>, ADR-0017 decision 8); <c>null</c> leaves it to the grants.</param>
public sealed record ComplianceProfile(
    string Id,
    string Name,
    int Version,
    IReadOnlyList<DataCategory> DataCategories,
    IReadOnlyList<DataClass> DataClasses,
    IReadOnlyList<string> Personas,
    IReadOnlyList<VendorAgreementType> VendorAgreementTypes,
    RetentionPolicy Retention,
    IReadOnlyList<RiskTierRule> RiskTierRules,
    IReadOnlyList<DetectorSetting> Detectors,
    BreakGlassPolicy? BreakGlass,
    IReadOnlyList<string> AuditRequiredFields,
    IReadOnlyDictionary<string, IReadOnlyList<string>> ControlCitations,
    IReadOnlyDictionary<string, AssuranceLevels>? AssuranceRequirements = null,
    RiskAxisRules? RiskAxes = null,
    IReadOnlyList<TierControls>? TierControls = null,
    LifecycleRules? Lifecycle = null,
    string? ContentCapture = null)
{
    /// <summary>The value that forbids content capture.</summary>
    public const string ContentCaptureForbidden = "forbidden";

    /// <summary>The value that leaves content capture to the grants.</summary>
    public const string ContentCapturePermitted = "permitted";
}
