namespace Registry.Domain.Compliance;

/// <summary>
/// Effective approval requirement for a risk tier after combining all active profiles.
/// </summary>
/// <param name="RequiredApprovals">Minimum distinct approvers.</param>
/// <param name="RequiredRoles">Roles that must each appear among the approvals.</param>
public sealed record ApprovalRequirement(int RequiredApprovals, IReadOnlySet<string> RequiredRoles)
{
    /// <summary>
    /// Requirement used for tiers no active profile mentions: no approvals beyond the assessment itself.
    /// </summary>
    public static ApprovalRequirement None { get; } = new(0, new HashSet<string>());
}

/// <summary>
/// Effective audit retention after combining all active profiles.
/// </summary>
/// <param name="MinimumYears">Longest minimum across profiles (or the approved override).</param>
/// <param name="MaximumYears">Shortest maximum across profiles (or the approved override), or <c>null</c>.</param>
/// <param name="Immutable">Whether any profile requires write-once storage.</param>
/// <param name="OverrideApprovalReference">Reference to the legal approval when an override resolved a conflict.</param>
public sealed record EffectiveRetention(int MinimumYears, int? MaximumYears, bool Immutable, string? OverrideApprovalReference);

/// <summary>
/// Explicit, legally approved retention period used when active profiles' minimum and maximum conflict.
/// </summary>
/// <param name="Years">Retention period to apply.</param>
/// <param name="ApprovalReference">Ticket or document reference for the legal approval.</param>
public sealed record RetentionOverride(int Years, string ApprovalReference);
