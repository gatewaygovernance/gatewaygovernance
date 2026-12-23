using Registry.Domain.Common;

namespace Registry.Domain.Compliance;

/// <summary>
/// Combines the active compliance profiles into one <see cref="ComplianceContext"/> using strictest-wins rules:
/// unions of vocabularies and requirements, the longest retention minimum, the shortest retention maximum,
/// the strictest detector mode and the highest approval counts.
/// </summary>
public static class ComplianceComposer
{
    /// <summary>
    /// Validates and composes the active profiles.
    /// </summary>
    /// <param name="profiles">Profiles to activate; at least one is required.</param>
    /// <param name="retentionOverride">Approved retention period used only to resolve a min/max retention conflict.</param>
    /// <returns>The composed rule set used by every domain decision.</returns>
    /// <exception cref="ComplianceProfileException">When a profile is invalid or the profiles conflict.</exception>
    public static ComplianceContext Compose(IReadOnlyList<ComplianceProfile> profiles, RetentionOverride? retentionOverride = null)
    {
        var errors = ValidateAll(profiles);
        ThrowIfAny(errors);

        var categories = MergeCategories(profiles);
        var dataClasses = MergeDataClasses(profiles, errors);
        var retention = MergeRetention(profiles, retentionOverride, errors);
        ThrowIfAny(errors);

        return new ComplianceContext(
            profiles,
            categories,
            dataClasses,
            profiles.SelectMany(p => p.Personas).ToHashSet(StringComparer.Ordinal),
            profiles.SelectMany(p => p.VendorAgreementTypes).GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First()),
            retention,
            MergeApprovals(profiles),
            MergeDetectors(profiles),
            MergeBreakGlass(profiles),
            profiles.SelectMany(p => p.AuditRequiredFields).ToHashSet(StringComparer.Ordinal),
            MergeAssurance(profiles),
            RiskAxisRules.Compose(profiles.Select(p => p.RiskAxes).OfType<RiskAxisRules>()),
            TierControls.Compose(profiles.SelectMany(p => p.TierControls ?? [])),
            LifecycleRules.Compose(profiles.Select(p => p.Lifecycle).OfType<LifecycleRules>()),
            TierControls.ComposeRequirements(profiles.SelectMany(p => p.TierControls ?? [])));
    }

    /// <summary>
    /// Composes assurance requirements: the highest level per axis for each category.
    /// </summary>
    private static Dictionary<string, AssuranceLevels> MergeAssurance(IReadOnlyList<ComplianceProfile> profiles) =>
        profiles.SelectMany(p => p.AssuranceRequirements ?? new Dictionary<string, AssuranceLevels>())
            .GroupBy(r => r.Key, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => new AssuranceLevels(g.Max(r => r.Value.Ial), g.Max(r => r.Value.Aal), g.Max(r => r.Value.Fal)),
                StringComparer.Ordinal);

    /// <summary>
    /// Validates each profile individually and rejects an empty or duplicated profile set.
    /// </summary>
    private static List<string> ValidateAll(IReadOnlyList<ComplianceProfile> profiles)
    {
        var errors = new List<string>();
        if (profiles.Count == 0) errors.Add("At least one compliance profile must be active.");

        foreach (var duplicate in profiles.GroupBy(p => p.Id).Where(g => g.Count() > 1))
        {
            errors.Add($"Profile '{duplicate.Key}' is activated more than once.");
        }

        foreach (var profile in profiles)
        {
            errors.AddRange(ProfileValidator.Validate(profile).Select(e => $"[{profile.Id}] {e}"));
        }

        return errors;
    }

    /// <summary>
    /// Merges categories by id: regulated if any profile says so, required agreements unioned.
    /// </summary>
    private static Dictionary<string, DataCategory> MergeCategories(IReadOnlyList<ComplianceProfile> profiles) =>
        profiles.SelectMany(p => p.DataCategories)
            .GroupBy(c => c.Id)
            .ToDictionary(
                g => g.Key,
                g => new DataCategory(
                    g.Key,
                    g.First().Name,
                    g.Any(c => c.Regulated),
                    TextSets.Normalize(g.SelectMany(c => c.RequiredVendorAgreements))));

    /// <summary>
    /// Merges data classes by id, taking the highest sensitivity; conflicting category assignments are errors.
    /// </summary>
    private static Dictionary<string, DataClass> MergeDataClasses(IReadOnlyList<ComplianceProfile> profiles, List<string> errors)
    {
        var merged = new Dictionary<string, DataClass>();
        foreach (var group in profiles.SelectMany(p => p.DataClasses).GroupBy(c => c.Id))
        {
            if (group.Select(c => c.Category).Distinct().Count() > 1)
            {
                errors.Add($"Data class '{group.Key}' is assigned to different categories by different profiles.");
                continue;
            }

            merged[group.Key] = group.First() with { Sensitivity = group.Max(c => c.Sensitivity) };
        }

        return merged;
    }

    /// <summary>
    /// Takes the longest minimum and shortest maximum. A maximum below the minimum is a conflict that only an
    /// approved <see cref="RetentionOverride"/> can resolve.
    /// </summary>
    private static EffectiveRetention MergeRetention(
        IReadOnlyList<ComplianceProfile> profiles,
        RetentionOverride? retentionOverride,
        List<string> errors)
    {
        var minimum = profiles.Max(p => p.Retention.MinimumYears);
        var maximum = profiles.Where(p => p.Retention.MaximumYears.HasValue).Min(p => p.Retention.MaximumYears);
        var immutable = profiles.Any(p => p.Retention.Immutable);
        var conflict = maximum is { } max && max < minimum;

        if (conflict && retentionOverride is null)
        {
            errors.Add($"Retention conflict: active profiles require at least {minimum} years but allow at most {maximum} years. " +
                       "Configure an approved retention override.");
        }
        else if (!conflict && retentionOverride is not null)
        {
            errors.Add("A retention override is configured but the active profiles do not conflict; remove the override.");
        }

        return conflict && retentionOverride is not null
            ? new EffectiveRetention(retentionOverride.Years, retentionOverride.Years, immutable, retentionOverride.ApprovalReference)
            : new EffectiveRetention(minimum, maximum, immutable, null);
    }

    /// <summary>
    /// Per pack, takes the strictest mode and unions the data classes each finding kind maps to.
    /// </summary>
    private static Dictionary<string, DetectorRule> MergeDetectors(IReadOnlyList<ComplianceProfile> profiles) =>
        profiles.SelectMany(p => p.Detectors)
            .GroupBy(d => d.Pack)
            .ToDictionary(
                g => g.Key,
                g => new DetectorRule(
                    g.Key,
                    g.Max(d => d.DefaultMode),
                    g.SelectMany(d => d.Findings)
                        .GroupBy(f => f.Key)
                        .ToDictionary(f => f.Key, f => (IReadOnlySet<string>)f.Select(x => x.Value).ToHashSet(StringComparer.Ordinal))));

    /// <summary>
    /// For each tier, takes the highest approval count and the union of required roles.
    /// </summary>
    private static Dictionary<int, ApprovalRequirement> MergeApprovals(IReadOnlyList<ComplianceProfile> profiles)
    {
        var requirements = new Dictionary<int, ApprovalRequirement>();
        foreach (var group in profiles.SelectMany(p => p.RiskTierRules).GroupBy(r => r.Tier))
        {
            var roles = group.SelectMany(r => r.RequiredApproverRoles).ToHashSet(StringComparer.Ordinal);
            var count = Math.Max(group.Max(r => r.RequiredApprovals), roles.Count);
            requirements[group.Key] = new ApprovalRequirement(count, roles);
        }

        return requirements;
    }

    /// <summary>
    /// Takes the shortest permitted duration and the highest approval count across profiles that define break-glass.
    /// </summary>
    private static BreakGlassPolicy? MergeBreakGlass(IReadOnlyList<ComplianceProfile> profiles)
    {
        var policies = profiles.Select(p => p.BreakGlass).OfType<BreakGlassPolicy>().ToList();
        if (policies.Count == 0) return null;

        return new BreakGlassPolicy(
            policies.Min(p => p.MaxDurationMinutes),
            policies.Max(p => p.RequiredApprovals),
            string.Join("; ", policies.Select(p => p.Citation).OfType<string>()));
    }

    /// <summary>
    /// Throws a <see cref="ComplianceProfileException"/> when any errors were collected.
    /// </summary>
    private static void ThrowIfAny(List<string> errors)
    {
        if (errors.Count > 0) throw new ComplianceProfileException(errors);
    }
}
