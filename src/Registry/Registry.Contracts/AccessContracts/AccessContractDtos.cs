namespace Registry.Contracts.AccessContracts;

/// <summary>Workflow state of a contract version.</summary>
public enum ContractStatus
{
    /// <summary>Editable draft.</summary>
    Draft,

    /// <summary>Awaiting compliance review.</summary>
    PendingReview,

    /// <summary>Reviewed; awaiting approval.</summary>
    Reviewed,

    /// <summary>Approved.</summary>
    Approved,

    /// <summary>Rejected.</summary>
    Rejected,

    /// <summary>Revoked.</summary>
    Revoked,
}

/// <summary>A grant: persona x capability x data classes.</summary>
/// <param name="Persona">Persona.</param>
/// <param name="ServerKey">Server key.</param>
/// <param name="ToolName">Capability name (tool, prompt or resource, per <paramref name="Kind"/>).</param>
/// <param name="DataClasses">Acknowledged data classes (must equal the capability's).</param>
/// <param name="CallsPerMinute">Per-capability ceiling, or <c>null</c> for the gateway default.</param>
/// <param name="Kind">Capability kind: <c>tool</c> (default), <c>prompt</c> or <c>resource</c>.</param>
/// <param name="CaptureContent">Whether telemetry may record content for this grant (never over regulated data).</param>
public sealed record ContractGrantDto(string Persona, string ServerKey, string ToolName, IReadOnlyList<string> DataClasses, int? CallsPerMinute, string? Kind = null, bool CaptureContent = false);

/// <summary>Request body to create or edit a draft contract version.</summary>
/// <param name="Grants">Grants.</param>
/// <param name="EffectiveFrom">Start of the enforceable window.</param>
/// <param name="ExpiresAt">End of the window.</param>
/// <param name="AgentCallsPerMinute">Agent-wide ceiling.</param>
/// <param name="ShadowUntil">End of a migration shadow period (at most 14 days after <paramref name="EffectiveFrom"/>), if any.</param>
/// <param name="Budgets">Spend and usage ceilings.</param>
/// <param name="Handoff">Where each persona's tasks go on a handoff to a person (ADR-0021).</param>
public sealed record ContractTermsRequest(
    IReadOnlyList<ContractGrantDto> Grants,
    DateTimeOffset EffectiveFrom,
    DateTimeOffset? ExpiresAt,
    int? AgentCallsPerMinute,
    DateTimeOffset? ShadowUntil = null,
    IReadOnlyList<ContractBudgetDto>? Budgets = null,
    IReadOnlyList<ContractHandoffRouteDto>? Handoff = null);

/// <summary>A handoff route for one persona (ADR-0021, AR-F11, AR-F12).</summary>
/// <param name="Persona">Persona.</param>
/// <param name="Role">Receiving role.</param>
/// <param name="Channel">Channel name (resolved by the agent's deployment).</param>
/// <param name="AckMinutes">Acknowledgement SLA in minutes.</param>
/// <param name="Fallback"><c>hold</c> or <c>close</c>.</param>
/// <param name="TranscriptAllowed">Whether the raw transcript may be sent.</param>
/// <param name="RealTime">Whether the role is a person reachable in real time (required from tier 3).</param>
public sealed record ContractHandoffRouteDto(string Persona, string Role, string Channel, int AckMinutes, string Fallback, bool TranscriptAllowed = false, bool RealTime = false);

/// <summary>A spend or usage ceiling (ADR-0016).</summary>
/// <param name="Persona">Persona, or <c>null</c> for the whole agent.</param>
/// <param name="TokensPerDay">Model tokens per UTC day.</param>
/// <param name="SpendPerMonth">Spend per calendar month.</param>
/// <param name="Currency">ISO 4217 currency of the spend limit.</param>
public sealed record ContractBudgetDto(string? Persona, long? TokensPerDay, decimal? SpendPerMonth, string? Currency);

/// <summary>Compliance review outcome.</summary>
/// <param name="Accept">Whether the review passed.</param>
/// <param name="Comment">Comment (required when rejecting).</param>
public sealed record ReviewRequest(bool Accept, string? Comment);

/// <summary>Approval (or rejection at approval).</summary>
/// <param name="Approve">Whether to approve.</param>
/// <param name="Comment">Comment (required when rejecting).</param>
public sealed record ApprovalDecisionRequest(bool Approve, string? Comment);

/// <summary>Revocation.</summary>
/// <param name="Reason">Reason.</param>
public sealed record RevokeRequest(string Reason);

/// <summary>An entry in the approval chain.</summary>
/// <param name="ActorId">Actor.</param>
/// <param name="Action">Action.</param>
/// <param name="At">Time.</param>
/// <param name="Comment">Comment.</param>
public sealed record WorkflowStepDto(string ActorId, string Action, DateTimeOffset At, string? Comment);

/// <summary>A contract version as returned by the API.</summary>
/// <param name="Id">Contract id.</param>
/// <param name="AgentId">Agent.</param>
/// <param name="Version">Version.</param>
/// <param name="Status">Status.</param>
/// <param name="EffectiveFrom">Window start.</param>
/// <param name="ExpiresAt">Window end.</param>
/// <param name="AgentCallsPerMinute">Agent-wide ceiling.</param>
/// <param name="Grants">Grants.</param>
/// <param name="SubmittedBy">Submitter.</param>
/// <param name="ReviewedBy">Reviewer.</param>
/// <param name="ApprovedBy">Approver.</param>
/// <param name="IsEnforceable">Whether the version is approved and inside its window now.</param>
/// <param name="History">Approval chain.</param>
/// <param name="CreatedAt">Creation time.</param>
/// <param name="UpdatedAt">Last change time.</param>
/// <param name="ShadowUntil">End of the migration shadow period, if any.</param>
/// <param name="Budgets">Spend and usage ceilings.</param>
/// <param name="Handoff">Handoff routes per persona.</param>
public sealed record AccessContractResponse(
    Guid Id,
    Guid AgentId,
    int Version,
    ContractStatus Status,
    DateTimeOffset EffectiveFrom,
    DateTimeOffset? ExpiresAt,
    int? AgentCallsPerMinute,
    IReadOnlyList<ContractGrantDto> Grants,
    string? SubmittedBy,
    string? ReviewedBy,
    string? ApprovedBy,
    bool IsEnforceable,
    IReadOnlyList<WorkflowStepDto> History,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ShadowUntil = null,
    IReadOnlyList<ContractBudgetDto>? Budgets = null,
    IReadOnlyList<ContractHandoffRouteDto>? Handoff = null);

/// <summary>Grant-level difference between two versions of an agent's contract.</summary>
/// <param name="FromVersion">Older version.</param>
/// <param name="ToVersion">Newer version.</param>
/// <param name="Added">Grants only in the newer version.</param>
/// <param name="Removed">Grants only in the older version.</param>
/// <param name="Unchanged">Grants in both.</param>
public sealed record ContractDiffResponse(
    int FromVersion,
    int ToVersion,
    IReadOnlyList<ContractGrantDto> Added,
    IReadOnlyList<ContractGrantDto> Removed,
    IReadOnlyList<ContractGrantDto> Unchanged);
