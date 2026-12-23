namespace Registry.Domain.Compliance;

/// <summary>
/// A family of sensitive data defined by a regulation (e.g. PHI, cardholder data, NPI).
/// </summary>
/// <param name="Id">Stable identifier referenced by agents and data classes.</param>
/// <param name="Name">Display name.</param>
/// <param name="Regulated">Whether agents touching this category are subject to regulated-data controls.</param>
/// <param name="RequiredVendorAgreements">Agreement type ids every vendor of an agent touching this category must hold.</param>
public sealed record DataCategory(string Id, string Name, bool Regulated, IReadOnlyList<string> RequiredVendorAgreements);

/// <summary>
/// A tag describing the kind of data a tool handles, optionally belonging to a sensitive category.
/// </summary>
/// <param name="Id">Stable identifier referenced by tools and access-contract grants.</param>
/// <param name="Category">Owning sensitive category id, or <c>null</c> for non-regulated data.</param>
/// <param name="Sensitivity">Sensitivity level of the data class.</param>
public sealed record DataClass(string Id, string? Category, SensitivityLevel Sensitivity);

/// <summary>
/// A kind of contract or attestation a vendor can hold (e.g. BAA, PCI AOC, DPA).
/// </summary>
/// <param name="Id">Stable identifier referenced by categories and vendor agreements.</param>
/// <param name="Name">Display name.</param>
/// <param name="Citation">Regulatory citation requiring the agreement, if any.</param>
public sealed record VendorAgreementType(string Id, string Name, string? Citation);

/// <summary>
/// Audit-record retention requirement declared by one profile.
/// </summary>
/// <param name="MinimumYears">Minimum years audit records must be kept.</param>
/// <param name="MaximumYears">Maximum years records may be kept (storage limitation), or <c>null</c> for no limit.</param>
/// <param name="Immutable">Whether records must be stored write-once (WORM).</param>
/// <param name="Citation">Regulatory citation for the requirement.</param>
public sealed record RetentionPolicy(int MinimumYears, int? MaximumYears, bool Immutable, string? Citation);

/// <summary>
/// Approval requirement for approving an agent assessed at a given risk tier.
/// </summary>
/// <param name="Tier">Risk tier (1-4) the rule applies to.</param>
/// <param name="RequiredApprovals">Minimum number of distinct approvers.</param>
/// <param name="RequiredApproverRoles">Roles that must each be represented among the approvers.</param>
public sealed record RiskTierRule(int Tier, int RequiredApprovals, IReadOnlyList<string> RequiredApproverRoles);

/// <summary>
/// Enables a sensitive-data detector pack in the gateway's inspection layer.
/// </summary>
/// <param name="Pack">Detector pack id (e.g. <c>health-record</c>, <c>payment-card</c>, <c>financial-account</c>).</param>
/// <param name="DefaultMode">Inspection mode applied when a tool does not override it.</param>
/// <param name="Findings">Finding kind (e.g. <c>pan</c>) to the profile data class it represents.</param>
public sealed record DetectorSetting(string Pack, InspectionMode DefaultMode, IReadOnlyDictionary<string, string> Findings);

/// <summary>
/// A detector pack after composition: the strictest mode and, per finding kind, every data class any profile maps it to.
/// </summary>
/// <param name="Pack">Detector pack id.</param>
/// <param name="Mode">Strictest default mode across profiles.</param>
/// <param name="Findings">Finding kind to data classes.</param>
public sealed record DetectorRule(string Pack, InspectionMode Mode, IReadOnlyDictionary<string, IReadOnlySet<string>> Findings);

/// <summary>
/// Constraints on emergency (break-glass) access grants.
/// </summary>
/// <param name="MaxDurationMinutes">Longest permitted emergency grant.</param>
/// <param name="RequiredApprovals">Distinct approvals required to open a grant.</param>
/// <param name="Citation">Regulatory citation for emergency access.</param>
public sealed record BreakGlassPolicy(int MaxDurationMinutes, int RequiredApprovals, string? Citation);
