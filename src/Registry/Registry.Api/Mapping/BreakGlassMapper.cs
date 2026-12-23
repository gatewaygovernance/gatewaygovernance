using Registry.Contracts.BreakGlass;
using Registry.Domain.BreakGlass;
using Registry.Infrastructure.Enforcement;

namespace Registry.Api.Mapping;

/// <summary>
/// Maps break-glass grants and enforcement records to API responses.
/// </summary>
public static class BreakGlassMapper
{
    /// <summary>
    /// Maps a break-glass grant.
    /// </summary>
    /// <param name="grant">Domain grant.</param>
    /// <param name="now">Evaluation time.</param>
    /// <returns>The response.</returns>
    public static BreakGlassResponse ToResponse(this BreakGlassGrant grant, DateTimeOffset now) => new(
        grant.Id,
        grant.AgentId,
        grant.Grants.Select(ContractMapper.ToDto).ToList(),
        grant.Reason,
        grant.RequestedBy,
        grant.RequestedAt,
        grant.DurationMinutes,
        grant.ApprovedBy,
        grant.Status.ToString().ToLowerInvariant(),
        grant.ActivatedAt,
        grant.ExpiresAt,
        grant.ClosedReason,
        grant.ReviewedBy,
        grant.ReviewSummary,
        grant.ReviewedAt,
        grant.IsActiveAt(now),
        grant.RequiresReview(now));

    /// <summary>
    /// Maps an enforcement record.
    /// </summary>
    /// <param name="record">Record.</param>
    /// <returns>The DTO.</returns>
    public static EnforcementRecordDto ToDto(this EnforcementRecord record) =>
        new(record.Id, record.AgentId, record.Level, record.Reason, record.SetBy, record.SetAt, record.ExpiresAt);
}
