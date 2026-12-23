namespace Registry.Contracts.Agents;

/// <summary>Outcome of a recertification.</summary>
public enum RecertificationDecision
{
    /// <summary>Keep the agent and its scopes.</summary>
    Renew,

    /// <summary>Keep the agent with fewer scopes (reduced through the contract workflow).</summary>
    Reduce,

    /// <summary>Retire the agent.</summary>
    Retire,
}

/// <summary>Request to record that a person has left (SP-03).</summary>
/// <param name="Reason">Source of the signal, e.g. an HR ticket or SCIM event id.</param>
public sealed record PersonDeactivationRequest(string Reason);

/// <summary>An agent whose sponsor left.</summary>
/// <param name="AgentId">Agent.</param>
/// <param name="ExternalKey">External key.</param>
/// <param name="ReassignBy">Deadline; the agent is suspended after it unless a sponsor is reassigned.</param>
public sealed record SponsorVacancyDto(Guid AgentId, string ExternalKey, DateTimeOffset ReassignBy);

/// <summary>Result of recording a departure.</summary>
/// <param name="PersonId">Person.</param>
/// <param name="DeactivatedAt">When the departure was recorded.</param>
/// <param name="Agents">Agents now waiting for a new sponsor.</param>
public sealed record PersonDeactivationResponse(Guid PersonId, DateTimeOffset DeactivatedAt, IReadOnlyList<SponsorVacancyDto> Agents);

/// <summary>Request to reassign an agent's sponsor.</summary>
/// <param name="SponsorId">New sponsor (an active person).</param>
/// <param name="Reason">Why.</param>
public sealed record SponsorReassignmentRequest(Guid SponsorId, string Reason);

/// <summary>Request to recertify an agent.</summary>
/// <param name="Decision">Decision.</param>
/// <param name="Notes">Notes; required for reduce and retire.</param>
public sealed record RecertificationRequest(RecertificationDecision Decision, string? Notes);

/// <summary>A recorded recertification.</summary>
/// <param name="Id">Record id.</param>
/// <param name="AgentId">Agent.</param>
/// <param name="Decision">Decision.</param>
/// <param name="DecidedBy">Reviewer.</param>
/// <param name="DecidedAt">When.</param>
/// <param name="Notes">Notes.</param>
/// <param name="GrantsReviewed">Grants in force at the decision (<c>persona/server/tool</c>).</param>
/// <param name="GrantsAdded">Grants added since the previous recertification.</param>
public sealed record RecertificationResponse(
    Guid Id, Guid AgentId, RecertificationDecision Decision, string DecidedBy, DateTimeOffset DecidedAt, string? Notes,
    IReadOnlyList<string> GrantsReviewed, IReadOnlyList<string> GrantsAdded);

/// <summary>An agent in the recertification campaign.</summary>
/// <param name="AgentId">Agent.</param>
/// <param name="ExternalKey">External key.</param>
/// <param name="Name">Name.</param>
/// <param name="SponsorId">Sponsor.</param>
/// <param name="State">Lifecycle state.</param>
/// <param name="DueAt">Recertification due.</param>
/// <param name="ExpiresAt">Expiry.</param>
/// <param name="LastRecertifiedAt">Last recertification.</param>
/// <param name="Grants">Grants in force now.</param>
/// <param name="GrantsAddedSinceLast">Grants added since the last recertification, to review first.</param>
/// <param name="EvaluationScore">Latest evaluation score.</param>
/// <param name="EvaluatedAt">When the latest evaluation ran.</param>
public sealed record RecertificationDueDto(
    Guid AgentId, string ExternalKey, string Name, Guid SponsorId, LifecycleState State, DateTimeOffset? DueAt, DateTimeOffset? ExpiresAt,
    DateTimeOffset? LastRecertifiedAt, IReadOnlyList<string> Grants, IReadOnlyList<string> GrantsAddedSinceLast,
    double? EvaluationScore = null, DateTimeOffset? EvaluatedAt = null);

/// <summary>Request to retire an agent.</summary>
/// <param name="Reason">Why.</param>
public sealed record RetirementRequest(string Reason);

/// <summary>A credential revocation.</summary>
/// <param name="Id">Record id.</param>
/// <param name="AgentId">Agent.</param>
/// <param name="EnvironmentType">Environment.</param>
/// <param name="PrincipalId">Identity principal.</param>
/// <param name="CredentialKind">Credential kind.</param>
/// <param name="Reason"><c>retirement</c> or <c>sponsor-departure</c>.</param>
/// <param name="Adapter">Provisioner adapter.</param>
/// <param name="Status"><c>revoked</c>, <c>pending</c> or <c>confirmed</c>.</param>
/// <param name="RequestedAt">When it was requested.</param>
/// <param name="Detail">What the adapter reported.</param>
/// <param name="ConfirmedBy">Who confirmed it.</param>
/// <param name="ConfirmedAt">When.</param>
public sealed record CredentialRevocationDto(
    Guid Id, Guid AgentId, EnvironmentType EnvironmentType, string PrincipalId, CredentialKind CredentialKind, string Reason, string Adapter,
    string Status, DateTimeOffset RequestedAt, string? Detail, string? ConfirmedBy, DateTimeOffset? ConfirmedAt);

/// <summary>Where an agent's retirement stands.</summary>
/// <param name="Agent">The agent.</param>
/// <param name="Retired">Whether retirement is complete.</param>
/// <param name="Revocations">Its credential revocations; pending ones block completion.</param>
public sealed record RetirementResponse(AgentResponse Agent, bool Retired, IReadOnlyList<CredentialRevocationDto> Revocations);

/// <summary>What one lifecycle sweep did.</summary>
/// <param name="RanAt">When.</param>
/// <param name="Scheduled">Agents given expiry and recertification dates for the first time.</param>
/// <param name="Suspended">Agents suspended for expiry or overdue recertification.</param>
/// <param name="SponsorSuspensions">Agents suspended because a departed sponsor was not reassigned.</param>
/// <param name="RetirementsCompleted">Retirements completed.</param>
/// <param name="DeadEscalationPaths">Active agents with no critical route and no sponsor in place (CP-O05).</param>
public sealed record LifecycleSweepReport(DateTimeOffset RanAt, int Scheduled, int Suspended, int SponsorSuspensions, int RetirementsCompleted, int DeadEscalationPaths = 0);

/// <summary>Request to promote an enterprise agent to its application-class successor (class-limits).</summary>
/// <param name="SuccessorId">The re-registered, active application-class agent.</param>
/// <param name="Reason">Why (e.g. the change ticket).</param>
public sealed record PromotionRequest(Guid SuccessorId, string Reason);

/// <summary>What one departure poll found (SP-03).</summary>
/// <param name="RanAt">When.</param>
/// <param name="Checked">Sponsors looked up in the directory.</param>
/// <param name="Departed">People recorded as departed.</param>
/// <param name="Halted">Whether the poll found too many departures and recorded none.</param>
public sealed record DeparturePollReport(DateTimeOffset RanAt, int Checked, IReadOnlyList<Guid> Departed, bool Halted);

/// <summary>Request to record an evaluation result.</summary>
/// <param name="Suite">Evaluation suite.</param>
/// <param name="Score">Score, 0-1.</param>
/// <param name="Dataset">Dataset.</param>
/// <param name="DatasetOwner">Dataset owner.</param>
/// <param name="EvaluatedAt">When it ran.</param>
/// <param name="Evidence">Evidence link.</param>
public sealed record EvaluationRequest(string Suite, double Score, string Dataset, string DatasetOwner, DateTimeOffset EvaluatedAt, string? Evidence);

/// <summary>A recorded evaluation result.</summary>
/// <param name="Id">Record id.</param>
/// <param name="AgentId">Agent.</param>
/// <param name="Suite">Suite.</param>
/// <param name="Score">Score.</param>
/// <param name="Dataset">Dataset.</param>
/// <param name="DatasetOwner">Dataset owner.</param>
/// <param name="EvaluatedAt">When it ran.</param>
/// <param name="Evidence">Evidence link.</param>
/// <param name="RecordedBy">Recording principal.</param>
public sealed record EvaluationResponse(Guid Id, Guid AgentId, string Suite, double Score, string Dataset, string DatasetOwner, DateTimeOffset EvaluatedAt, string? Evidence, string RecordedBy);

/// <summary>Whether one agent may call another (AR-F08).</summary>
/// <param name="Allowed">Whether the call may proceed.</param>
/// <param name="Reason">Why not, when refused.</param>
public sealed record DelegationDecision(bool Allowed, string? Reason);

/// <summary>An agent in its sponsor's view (ID-F04, SP-04).</summary>
/// <param name="Id">Agent.</param>
/// <param name="ExternalKey">External key.</param>
/// <param name="Name">Name.</param>
/// <param name="Purpose">Purpose.</param>
/// <param name="Audience">Audience.</param>
/// <param name="State">Lifecycle state.</param>
/// <param name="RiskTier">Risk tier.</param>
/// <param name="RegulatedCategories">Regulated data categories the agent reaches.</param>
/// <param name="ActiveGrants">Grants in force (<c>persona/server/tool</c>).</param>
/// <param name="RecertificationDueAt">Next recertification.</param>
/// <param name="ExpiresAt">Expiry.</param>
/// <param name="SponsoredEnvironments">Environments the caller sponsors: all of them, or only those with the caller as override.</param>
/// <param name="EvaluationScore">Latest evaluation score.</param>
/// <param name="EvaluatedAt">When the latest evaluation ran.</param>
public sealed record SponsoredAgentDto(
    Guid Id, string ExternalKey, string Name, string? Purpose, string? Audience, LifecycleState State, int RiskTier, IReadOnlyList<string> RegulatedCategories,
    IReadOnlyList<string> ActiveGrants, DateTimeOffset? RecertificationDueAt, DateTimeOffset? ExpiresAt, IReadOnlyList<EnvironmentType> SponsoredEnvironments,
    double? EvaluationScore = null, DateTimeOffset? EvaluatedAt = null);
