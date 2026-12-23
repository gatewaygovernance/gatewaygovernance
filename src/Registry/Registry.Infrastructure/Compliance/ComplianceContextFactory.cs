using Registry.Domain.Compliance;

namespace Registry.Infrastructure.Compliance;

/// <summary>
/// Builds the process-wide <see cref="ComplianceContext"/> from configuration at startup. Any profile error stops the
/// service from starting (fail closed) rather than enforcing an incomplete rule set.
/// </summary>
public static class ComplianceContextFactory
{
    /// <summary>
    /// Loads the active profiles and composes them.
    /// </summary>
    /// <param name="options">Compliance options.</param>
    /// <param name="contentRootPath">Base path for a relative profile directory.</param>
    /// <returns>The composed context.</returns>
    /// <exception cref="ComplianceProfileException">When profiles are missing, invalid or conflicting.</exception>
    public static ComplianceContext Create(ComplianceProfileOptions options, string contentRootPath)
    {
        var directory = Path.GetFullPath(options.Directory, contentRootPath);
        var profiles = ComplianceProfileLoader.LoadActive(directory, options.Active);
        var retentionOverride = options.RetentionOverride is { } o ? new RetentionOverride(o.Years, o.ApprovalReference) : null;
        return ComplianceComposer.Compose(profiles, retentionOverride);
    }
}
