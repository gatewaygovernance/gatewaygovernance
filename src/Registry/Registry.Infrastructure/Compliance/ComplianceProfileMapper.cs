using Platform.Controls.Catalog;
using Registry.Domain.Common;
using Registry.Domain.Compliance;

namespace Registry.Infrastructure.Compliance;

/// <summary>
/// Converts the YAML document shape of a profile into the immutable domain model.
/// </summary>
internal static class ComplianceProfileMapper
{
    /// <summary>
    /// Maps a parsed profile document to a <see cref="ComplianceProfile"/>.
    /// </summary>
    /// <param name="document">Parsed YAML document.</param>
    /// <returns>The domain profile.</returns>
    /// <exception cref="DomainRuleException">When an enum value (sensitivity, inspection mode) is invalid.</exception>
    public static ComplianceProfile ToDomain(ProfileDocument document) => new(
        document.Id,
        document.Name,
        document.Version,
        document.DataCategories.Select(c => new DataCategory(c.Id, c.Name, c.Regulated, TextSets.Normalize(c.RequiredVendorAgreements))).ToList(),
        document.DataClasses.Select(c => new DataClass(c.Id, c.Category, EnumText.Parse<SensitivityLevel>(c.Sensitivity, "sensitivity"))).ToList(),
        TextSets.Normalize(document.Personas),
        document.VendorAgreementTypes.Select(t => new VendorAgreementType(t.Id, t.Name, t.Citation)).ToList(),
        new RetentionPolicy(document.Retention.MinimumYears, document.Retention.MaximumYears, document.Retention.Immutable, document.Retention.Citation),
        document.RiskTierRules.Select(r => new RiskTierRule(r.Tier, r.RequiredApprovals, TextSets.Normalize(r.RequiredApproverRoles))).ToList(),
        document.Detectors.Select(d => new DetectorSetting(d.Pack, EnumText.Parse<InspectionMode>(d.DefaultMode, "defaultMode"), d.Findings)).ToList(),
        document.BreakGlass is { } bg ? new BreakGlassPolicy(bg.MaxDurationMinutes, bg.RequiredApprovals, bg.Citation) : null,
        TextSets.Normalize(document.AuditRequiredFields),
        Citations(document.ControlCitations),
        document.AssuranceRequirements.ToDictionary(r => r.Category, r => new AssuranceLevels(r.Ial, r.Aal, r.Fal).Validated(), StringComparer.Ordinal),
        document.RiskAxes is { } axes ? new RiskAxisRules(Scores(axes.Persona), Scores(axes.Data), Scores(axes.Action), Scores(axes.OutputImpact), Scores(axes.Channel)) : null,
        document.TierControls.Select(t => new TierControls(t.Tier, Floors(t.Floors), t.RequireHumanApprovalForWrites, t.MaxSessionMinutes)).ToList(),
        document.Lifecycle is { } lifecycle
            ? new LifecycleRules(Class(lifecycle.Enterprise), Class(lifecycle.Application), lifecycle.SponsorDepartureGraceBusinessDays, lifecycle.PersonaReviewGraceDays)
            : null,
        document.ContentCapture);

    /// <summary>
    /// Maps a tier's floors to current control keys; the strictest wins when a control is given under two ids.
    /// </summary>
    private static Dictionary<string, string> Floors(Dictionary<string, string> floors) =>
        floors.GroupBy(f => ControlCatalog.Canonical(f.Key), f => f.Value.ToLowerInvariant(), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Aggregate(TierControls.Stricter), StringComparer.Ordinal);

    /// <summary>
    /// Maps citations to current control keys, joining those given under two ids.
    /// </summary>
    private static Dictionary<string, IReadOnlyList<string>> Citations(Dictionary<string, List<string>> citations) =>
        citations.GroupBy(c => ControlCatalog.Canonical(c.Key), c => c.Value, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.SelectMany(v => v).Distinct(StringComparer.Ordinal)], StringComparer.Ordinal);

    /// <summary>
    /// Maps one class's lifecycle timings.
    /// </summary>
    private static ClassLifecycle? Class(ClassLifecycleDocument? document) =>
        document is null ? null : new ClassLifecycle(document.ExpiresAfterDays, document.RecertifyEveryDays);

    /// <summary>
    /// Validates axis scores (1-4).
    /// </summary>
    private static Dictionary<string, int> Scores(Dictionary<string, int> scores) =>
        scores.ToDictionary(s => s.Key, s => Guard.InRange(s.Value, 1, 4, "riskAxisScore"), StringComparer.OrdinalIgnoreCase);
}
