namespace Registry.Domain.Compliance;

/// <summary>
/// Validates the internal consistency of a single compliance profile before it is composed with others.
/// </summary>
public static class ProfileValidator
{
    /// <summary>
    /// Checks identifiers, cross-references, retention bounds and approval rules of one profile.
    /// </summary>
    /// <param name="profile">The profile to validate.</param>
    /// <returns>Every error found; empty when the profile is valid.</returns>
    public static IReadOnlyList<string> Validate(ComplianceProfile profile)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(profile.Id)) errors.Add("Profile id is required.");
        if (string.IsNullOrWhiteSpace(profile.Name)) errors.Add("Profile name is required.");
        if (profile.Version < 1) errors.Add("Profile version must be at least 1.");
        if (profile.ContentCapture is { } capture && capture is not (ComplianceProfile.ContentCaptureForbidden or ComplianceProfile.ContentCapturePermitted))
        {
            errors.Add($"contentCapture '{capture}' must be '{ComplianceProfile.ContentCapturePermitted}' or '{ComplianceProfile.ContentCaptureForbidden}'.");
        }

        AddDuplicateErrors(errors, "data category", profile.DataCategories.Select(c => c.Id));
        AddDuplicateErrors(errors, "data class", profile.DataClasses.Select(c => c.Id));
        AddDuplicateErrors(errors, "vendor agreement type", profile.VendorAgreementTypes.Select(t => t.Id));
        AddDuplicateErrors(errors, "persona", profile.Personas);
        AddDuplicateErrors(errors, "detector pack", profile.Detectors.Select(d => d.Pack));
        foreach (var (pack, kind, dataClass) in profile.Detectors.SelectMany(d => d.Findings.Select(f => (d.Pack, f.Key, f.Value))))
        {
            if (profile.DataClasses.All(c => c.Id != dataClass))
            {
                errors.Add($"Detector pack '{pack}' maps finding '{kind}' to undefined data class '{dataClass}'.");
            }
        }
        AddDuplicateErrors(errors, "risk tier rule", profile.RiskTierRules.Select(r => r.Tier.ToString()));

        ValidateReferences(profile, errors);
        ValidateRetention(profile.Retention, errors);
        ValidateRiskTierRules(profile.RiskTierRules, errors);
        ValidateBreakGlass(profile.BreakGlass, errors);
        TierControls.Validate(profile.TierControls ?? [], errors);
        LifecycleRules.Validate(profile.Lifecycle, errors);

        return errors;
    }

    /// <summary>
    /// Ensures data classes reference defined categories and categories reference defined agreement types.
    /// </summary>
    private static void ValidateReferences(ComplianceProfile profile, List<string> errors)
    {
        var categoryIds = profile.DataCategories.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var agreementIds = profile.VendorAgreementTypes.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);

        foreach (var dataClass in profile.DataClasses.Where(c => c.Category is not null && !categoryIds.Contains(c.Category)))
        {
            errors.Add($"Data class '{dataClass.Id}' references unknown category '{dataClass.Category}'.");
        }

        foreach (var category in profile.DataCategories)
        {
            foreach (var agreement in category.RequiredVendorAgreements.Where(a => !agreementIds.Contains(a)))
            {
                errors.Add($"Category '{category.Id}' requires unknown vendor agreement type '{agreement}'.");
            }
        }
    }

    /// <summary>
    /// Ensures retention bounds are non-negative and the maximum is not below the minimum.
    /// </summary>
    private static void ValidateRetention(RetentionPolicy retention, List<string> errors)
    {
        if (retention.MinimumYears < 0) errors.Add("Retention minimumYears cannot be negative.");
        if (retention.MaximumYears is { } max && max < retention.MinimumYears)
        {
            errors.Add("Retention maximumYears cannot be lower than minimumYears.");
        }
    }

    /// <summary>
    /// Ensures tier rules target tiers 1-4 and require at least one approver per required role.
    /// </summary>
    private static void ValidateRiskTierRules(IReadOnlyList<RiskTierRule> rules, List<string> errors)
    {
        foreach (var rule in rules)
        {
            if (rule.Tier is < 1 or > 4) errors.Add($"Risk tier rule tier {rule.Tier} must be between 1 and 4.");
            if (rule.RequiredApprovals < 0) errors.Add($"Risk tier {rule.Tier} requiredApprovals cannot be negative.");
            if (rule.RequiredApproverRoles.Count > rule.RequiredApprovals)
            {
                errors.Add($"Risk tier {rule.Tier} lists more required roles than required approvals.");
            }
        }
    }

    /// <summary>
    /// Ensures break-glass limits are positive when a policy is declared.
    /// </summary>
    private static void ValidateBreakGlass(BreakGlassPolicy? breakGlass, List<string> errors)
    {
        if (breakGlass is null) return;
        if (breakGlass.MaxDurationMinutes < 1) errors.Add("Break-glass maxDurationMinutes must be positive.");
        if (breakGlass.RequiredApprovals < 1) errors.Add("Break-glass requiredApprovals must be positive.");
    }

    /// <summary>
    /// Adds an error for every identifier that appears more than once.
    /// </summary>
    private static void AddDuplicateErrors(List<string> errors, string kind, IEnumerable<string> ids)
    {
        foreach (var duplicate in ids.GroupBy(id => id, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            errors.Add($"Duplicate {kind} '{duplicate.Key}'.");
        }
    }
}
