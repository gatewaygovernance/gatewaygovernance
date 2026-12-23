using Platform.Policy;
using Registry.Domain.Compliance;

namespace Registry.Infrastructure.Compliance;

/// <summary>
/// Projects the composed compliance rules onto what gateways enforce: detector packs with modes and finding mappings,
/// required audit fields, retention, the regulated categories and whether content capture is forbidden. Gateways receive this inside every effective policy.
/// </summary>
public static class GatewayComplianceProjection
{
    /// <summary>
    /// Builds the gateway settings for the active profiles.
    /// </summary>
    /// <param name="compliance">Composed compliance rules.</param>
    /// <returns>The settings.</returns>
    public static ComplianceSettingsDto ToGatewaySettings(this ComplianceContext compliance) => new(
        compliance.Profiles.Select(p => p.Id).ToList(),
        compliance.DetectorRules.Values
            .OrderBy(d => d.Pack, StringComparer.Ordinal)
            .Select(d => new DetectorRuleDto(
                d.Pack,
                d.Mode.ToString().ToLowerInvariant(),
                d.Findings.ToDictionary(f => f.Key, f => (IReadOnlyList<string>)f.Value.Order(StringComparer.Ordinal).ToList())))
            .ToList(),
        compliance.AuditRequiredFields.Order(StringComparer.Ordinal).ToList(),
        compliance.Retention.MinimumYears,
        compliance.Retention.Immutable,
        compliance.Categories.Values.Where(c => c.Regulated).Select(c => c.Id).Order(StringComparer.Ordinal).ToList(),
        compliance.Profiles.Any(p => p.ContentCapture == ComplianceProfile.ContentCaptureForbidden));
}
