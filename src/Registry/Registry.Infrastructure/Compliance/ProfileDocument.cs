namespace Registry.Infrastructure.Compliance;

/// <summary>
/// YAML shape of a compliance profile file. Mirrors <c>config/compliance-profiles/profile.schema.json</c>;
/// converted to the domain model by <see cref="ComplianceProfileMapper"/>.
/// </summary>
internal sealed class ProfileDocument
{
    /// <summary>Profile id.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Profile version.</summary>
    public int Version { get; set; }

    /// <summary>Free-text description.</summary>
    public string? Description { get; set; }

    /// <summary>Sensitive data categories.</summary>
    public List<CategoryDocument> DataCategories { get; set; } = [];

    /// <summary>Data classes.</summary>
    public List<DataClassDocument> DataClasses { get; set; } = [];

    /// <summary>Personas.</summary>
    public List<string> Personas { get; set; } = [];

    /// <summary>Vendor agreement types.</summary>
    public List<AgreementTypeDocument> VendorAgreementTypes { get; set; } = [];

    /// <summary>Retention requirement.</summary>
    public RetentionDocument Retention { get; set; } = new();

    /// <summary>Approval rules per risk tier.</summary>
    public List<RiskTierRuleDocument> RiskTierRules { get; set; } = [];

    /// <summary>Detector packs.</summary>
    public List<DetectorDocument> Detectors { get; set; } = [];

    /// <summary>Break-glass constraints.</summary>
    public BreakGlassDocument? BreakGlass { get; set; }

    /// <summary>Required audit fields.</summary>
    public List<string> AuditRequiredFields { get; set; } = [];

    /// <summary>Requirement id to citations.</summary>
    public Dictionary<string, List<string>> ControlCitations { get; set; } = new();

    /// <summary>Controls the regime requires; read by each component's controls (Platform.Controls), not by the registry domain.</summary>
    public List<RequiredControlDocument> RequiredControls { get; set; } = [];

    /// <summary>Longest control exception the regime allows; read by Platform.Controls.</summary>
    public int? MaxExceptionDays { get; set; }

    /// <summary>Minimum persona assurance per regulated category (ADR-0012).</summary>
    public List<AssuranceRequirementDocument> AssuranceRequirements { get; set; } = [];

    /// <summary>Risk axis scoring (ADR-0012); unset values keep the platform defaults.</summary>
    public RiskAxesDocument? RiskAxes { get; set; }

    /// <summary>Control floors per risk tier (ADR-0012).</summary>
    public List<TierControlsDocument> TierControls { get; set; } = [];

    /// <summary>Lifecycle timings (ADR-0012); unset values keep the platform defaults.</summary>
    public LifecycleDocument? Lifecycle { get; set; }

    /// <summary>Whether telemetry may capture model content (<c>permitted</c> or <c>forbidden</c>, ADR-0017 decision 8).</summary>
    public string? ContentCapture { get; set; }
}

/// <summary>YAML shape of the lifecycle section.</summary>
internal sealed class LifecycleDocument
{
    /// <summary>Enterprise agents.</summary>
    public ClassLifecycleDocument? Enterprise { get; set; }

    /// <summary>Application agents.</summary>
    public ClassLifecycleDocument? Application { get; set; }

    /// <summary>Business days to reassign a departed sponsor.</summary>
    public int? SponsorDepartureGraceBusinessDays { get; set; }

    /// <summary>Days past a persona's review date before it stops being usable.</summary>
    public int? PersonaReviewGraceDays { get; set; }
}

/// <summary>YAML shape of one agent class's lifecycle timings.</summary>
internal sealed class ClassLifecycleDocument
{
    /// <summary>Days until expiry.</summary>
    public int? ExpiresAfterDays { get; set; }

    /// <summary>Days between recertifications.</summary>
    public int? RecertifyEveryDays { get; set; }
}

/// <summary>YAML shape of one tier's control floors.</summary>
internal sealed class TierControlsDocument
{
    /// <summary>Risk tier.</summary>
    public int Tier { get; set; }

    /// <summary>Control id to lowest mode.</summary>
    public Dictionary<string, string> Floors { get; set; } = [];

    /// <summary>Whether every call to a writing tool needs the person's approval.</summary>
    public bool RequireHumanApprovalForWrites { get; set; }

    /// <summary>Longest session in minutes, if limited.</summary>
    public int? MaxSessionMinutes { get; set; }
}

/// <summary>YAML shape of risk axis scoring: value to score (1-4) per axis.</summary>
internal sealed class RiskAxesDocument
{
    /// <summary>Persona audience scores.</summary>
    public Dictionary<string, int> Persona { get; set; } = [];

    /// <summary>Data sensitivity scores, and <c>regulated</c>.</summary>
    public Dictionary<string, int> Data { get; set; } = [];

    /// <summary>Action scores.</summary>
    public Dictionary<string, int> Action { get; set; } = [];

    /// <summary>Output impact scores.</summary>
    public Dictionary<string, int> OutputImpact { get; set; } = [];

    /// <summary>Channel scores.</summary>
    public Dictionary<string, int> Channel { get; set; } = [];
}

/// <summary>YAML shape of a persona assurance requirement.</summary>
internal sealed class AssuranceRequirementDocument
{
    /// <summary>Regulated category.</summary>
    public string Category { get; set; } = string.Empty;

    /// <summary>Minimum identity assurance level.</summary>
    public int Ial { get; set; } = 1;

    /// <summary>Minimum authenticator assurance level.</summary>
    public int Aal { get; set; } = 1;

    /// <summary>Minimum federation assurance level.</summary>
    public int Fal { get; set; } = 1;
}

/// <summary>YAML shape of a required control (validated by Platform.Controls).</summary>
internal sealed class RequiredControlDocument
{
    /// <summary>Control id.</summary>
    public string Control { get; set; } = string.Empty;

    /// <summary>Lowest mode allowed.</summary>
    public string? MinimumMode { get; set; }

    /// <summary>Whether an approved exception may go below the minimum.</summary>
    public bool ExceptionsAllowed { get; set; }
}

/// <summary>YAML shape of a data category.</summary>
internal sealed class CategoryDocument
{
    /// <summary>Category id.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Whether the category is regulated.</summary>
    public bool Regulated { get; set; }

    /// <summary>Required vendor agreement type ids.</summary>
    public List<string> RequiredVendorAgreements { get; set; } = [];
}

/// <summary>YAML shape of a data class.</summary>
internal sealed class DataClassDocument
{
    /// <summary>Data class id.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Owning category id, or null.</summary>
    public string? Category { get; set; }

    /// <summary>Sensitivity level name.</summary>
    public string Sensitivity { get; set; } = string.Empty;
}

/// <summary>YAML shape of a vendor agreement type.</summary>
internal sealed class AgreementTypeDocument
{
    /// <summary>Agreement type id.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Regulatory citation.</summary>
    public string? Citation { get; set; }
}

/// <summary>YAML shape of a retention requirement.</summary>
internal sealed class RetentionDocument
{
    /// <summary>Minimum years.</summary>
    public int MinimumYears { get; set; }

    /// <summary>Maximum years, or null.</summary>
    public int? MaximumYears { get; set; }

    /// <summary>Whether WORM storage is required.</summary>
    public bool Immutable { get; set; }

    /// <summary>Regulatory citation.</summary>
    public string? Citation { get; set; }
}

/// <summary>YAML shape of a risk tier rule.</summary>
internal sealed class RiskTierRuleDocument
{
    /// <summary>Risk tier.</summary>
    public int Tier { get; set; }

    /// <summary>Required distinct approvals.</summary>
    public int RequiredApprovals { get; set; }

    /// <summary>Roles that must approve.</summary>
    public List<string> RequiredApproverRoles { get; set; } = [];
}

/// <summary>YAML shape of a detector setting.</summary>
internal sealed class DetectorDocument
{
    /// <summary>Detector pack id.</summary>
    public string Pack { get; set; } = string.Empty;

    /// <summary>Default inspection mode name.</summary>
    public string DefaultMode { get; set; } = string.Empty;

    /// <summary>Finding kind to data class id.</summary>
    public Dictionary<string, string> Findings { get; set; } = [];
}

/// <summary>YAML shape of break-glass constraints.</summary>
internal sealed class BreakGlassDocument
{
    /// <summary>Longest permitted grant.</summary>
    public int MaxDurationMinutes { get; set; }

    /// <summary>Required approvals.</summary>
    public int RequiredApprovals { get; set; }

    /// <summary>Regulatory citation.</summary>
    public string? Citation { get; set; }
}
