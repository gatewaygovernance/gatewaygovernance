using Registry.Contracts.Compliance;
using Registry.Domain.Compliance;

namespace Registry.Api.Mapping;

/// <summary>
/// Maps the composed compliance rules to the API contract consumed by gateways and UIs.
/// </summary>
public static class ComplianceMapper
{
    /// <summary>
    /// Maps the composed context.
    /// </summary>
    /// <param name="compliance">Composed compliance rules.</param>
    /// <returns>The API response.</returns>
    public static ComplianceContextDto ToDto(this ComplianceContext compliance) => new(
        compliance.Profiles.Select(p => new ProfileSummaryDto(p.Id, p.Name, p.Version)).ToList(),
        compliance.Categories.Values.OrderBy(c => c.Id)
            .Select(c => new DataCategoryDto(c.Id, c.Name, c.Regulated, c.RequiredVendorAgreements)).ToList(),
        compliance.DataClasses.Values.OrderBy(c => c.Id)
            .Select(c => new DataClassDto(c.Id, c.Category, ToKebab(c.Sensitivity))).ToList(),
        compliance.Personas.Order().ToList(),
        compliance.AgreementTypes.Keys.Order().ToList(),
        new RetentionDto(
            compliance.Retention.MinimumYears,
            compliance.Retention.MaximumYears,
            compliance.Retention.Immutable,
            compliance.Retention.OverrideApprovalReference),
        Enumerable.Range(1, 4)
            .Select(tier => (tier, requirement: compliance.ApprovalRequirementFor(tier)))
            .Select(x => new ApprovalRequirementDto(x.tier, x.requirement.RequiredApprovals, x.requirement.RequiredRoles.Order().ToList()))
            .ToList(),
        compliance.Detectors.ToDictionary(d => d.Key, d => ToKebab(d.Value)),
        compliance.BreakGlass is { } bg ? new BreakGlassDto(bg.MaxDurationMinutes, bg.RequiredApprovals) : null,
        compliance.AuditRequiredFields.Order().ToList());

    /// <summary>
    /// Renders an enum value in the API's lower-case wire form.
    /// </summary>
    private static string ToKebab(Enum value) => value.ToString().ToLowerInvariant();
}
