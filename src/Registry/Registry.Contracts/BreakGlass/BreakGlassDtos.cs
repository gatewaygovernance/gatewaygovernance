using Registry.Contracts.AccessContracts;

namespace Registry.Contracts.BreakGlass;

/// <summary>Request for emergency access.</summary>
/// <param name="Grants">Emergency grants.</param>
/// <param name="Reason">Justification (incident reference).</param>
/// <param name="DurationMinutes">Requested duration (bounded by the active profiles).</param>
public sealed record BreakGlassRequest(IReadOnlyList<ContractGrantDto> Grants, string Reason, int DurationMinutes);

/// <summary>Post-incident review.</summary>
/// <param name="Summary">Review summary.</param>
public sealed record BreakGlassReviewRequest(string Summary);

/// <summary>A break-glass grant as returned by the API.</summary>
/// <param name="Id">Grant id.</param>
/// <param name="AgentId">Agent.</param>
/// <param name="Grants">Emergency grants.</param>
/// <param name="Reason">Justification.</param>
/// <param name="RequestedBy">Requester.</param>
/// <param name="RequestedAt">Request time.</param>
/// <param name="DurationMinutes">Duration.</param>
/// <param name="ApprovedBy">Approvers.</param>
/// <param name="Status">requested, active or revoked.</param>
/// <param name="ActivatedAt">Activation time.</param>
/// <param name="ExpiresAt">Expiry.</param>
/// <param name="ClosedReason">Revocation detail.</param>
/// <param name="ReviewedBy">Reviewer.</param>
/// <param name="ReviewSummary">Review summary.</param>
/// <param name="ReviewedAt">Review time.</param>
/// <param name="IsActive">Whether access is granted now.</param>
/// <param name="RequiresReview">Whether a post-incident review is outstanding.</param>
public sealed record BreakGlassResponse(
    Guid Id,
    Guid AgentId,
    IReadOnlyList<ContractGrantDto> Grants,
    string Reason,
    string RequestedBy,
    DateTimeOffset RequestedAt,
    int DurationMinutes,
    IReadOnlyList<string> ApprovedBy,
    string Status,
    DateTimeOffset? ActivatedAt,
    DateTimeOffset? ExpiresAt,
    string? ClosedReason,
    string? ReviewedBy,
    string? ReviewSummary,
    DateTimeOffset? ReviewedAt,
    bool IsActive,
    bool RequiresReview);

/// <summary>A mirrored gateway enforcement action.</summary>
/// <param name="Id">Record id.</param>
/// <param name="AgentId">Agent, or null for deny-all.</param>
/// <param name="Level">Level.</param>
/// <param name="Reason">Justification.</param>
/// <param name="SetBy">Actor.</param>
/// <param name="SetAt">Time set.</param>
/// <param name="ExpiresAt">Expiry.</param>
public sealed record EnforcementRecordDto(Guid Id, Guid? AgentId, string Level, string Reason, string SetBy, DateTimeOffset SetAt, DateTimeOffset? ExpiresAt);
