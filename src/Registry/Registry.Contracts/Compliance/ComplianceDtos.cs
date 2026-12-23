namespace Registry.Contracts.Compliance;

/// <summary>Summary of an active compliance profile.</summary>
/// <param name="Id">Profile id.</param>
/// <param name="Name">Profile name.</param>
/// <param name="Version">Profile version.</param>
public sealed record ProfileSummaryDto(string Id, string Name, int Version);

/// <summary>A sensitive data category.</summary>
/// <param name="Id">Category id.</param>
/// <param name="Name">Display name.</param>
/// <param name="Regulated">Whether the category is regulated.</param>
/// <param name="RequiredVendorAgreements">Agreement types vendors must hold.</param>
public sealed record DataCategoryDto(string Id, string Name, bool Regulated, IReadOnlyList<string> RequiredVendorAgreements);

/// <summary>A data class.</summary>
/// <param name="Id">Data class id.</param>
/// <param name="Category">Owning category, or <c>null</c>.</param>
/// <param name="Sensitivity">Sensitivity level name.</param>
public sealed record DataClassDto(string Id, string? Category, string Sensitivity);

/// <summary>Effective approval requirement for one risk tier.</summary>
/// <param name="Tier">Risk tier.</param>
/// <param name="RequiredApprovals">Distinct approvers required.</param>
/// <param name="RequiredRoles">Roles that must approve.</param>
public sealed record ApprovalRequirementDto(int Tier, int RequiredApprovals, IReadOnlyList<string> RequiredRoles);

/// <summary>Effective audit retention.</summary>
/// <param name="MinimumYears">Minimum years.</param>
/// <param name="MaximumYears">Maximum years, or <c>null</c>.</param>
/// <param name="Immutable">Whether WORM storage is required.</param>
/// <param name="OverrideApprovalReference">Legal approval reference when an override is in effect.</param>
public sealed record RetentionDto(int MinimumYears, int? MaximumYears, bool Immutable, string? OverrideApprovalReference);

/// <summary>Effective break-glass constraints.</summary>
/// <param name="MaxDurationMinutes">Longest permitted grant.</param>
/// <param name="RequiredApprovals">Approvals required.</param>
public sealed record BreakGlassDto(int MaxDurationMinutes, int RequiredApprovals);

/// <summary>The composed rule set from all active compliance profiles, consumed by gateways and UIs.</summary>
/// <param name="ActiveProfiles">Active profiles.</param>
/// <param name="Categories">Sensitive data categories.</param>
/// <param name="DataClasses">Data classes.</param>
/// <param name="Personas">Personas.</param>
/// <param name="AgreementTypes">Vendor agreement type ids.</param>
/// <param name="Retention">Effective retention.</param>
/// <param name="ApprovalRequirements">Approval requirement per tier.</param>
/// <param name="Detectors">Detector pack to default inspection mode.</param>
/// <param name="BreakGlass">Break-glass constraints, or <c>null</c>.</param>
/// <param name="AuditRequiredFields">Fields required on gateway audit events.</param>
public sealed record ComplianceContextDto(
    IReadOnlyList<ProfileSummaryDto> ActiveProfiles,
    IReadOnlyList<DataCategoryDto> Categories,
    IReadOnlyList<DataClassDto> DataClasses,
    IReadOnlyList<string> Personas,
    IReadOnlyList<string> AgreementTypes,
    RetentionDto Retention,
    IReadOnlyList<ApprovalRequirementDto> ApprovalRequirements,
    IReadOnlyDictionary<string, string> Detectors,
    BreakGlassDto? BreakGlass,
    IReadOnlyList<string> AuditRequiredFields);
