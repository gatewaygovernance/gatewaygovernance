namespace Registry.Contracts.Agents;

/// <summary>Request to move an agent to another lifecycle state.</summary>
/// <param name="Target">Requested state.</param>
/// <param name="Reason">Optional reason recorded on the state-change event.</param>
public sealed record TransitionRequest(LifecycleState Target, string? Reason);

/// <summary>Request to record a risk assessment for an agent. The caller is recorded as the assessor.</summary>
/// <param name="Tier">Assessed risk tier 1-4.</param>
/// <param name="Summary">Assessment summary.</param>
/// <param name="EvidenceReference">Pointer to supporting evidence.</param>
public sealed record RiskAssessmentRequest(int Tier, string Summary, string? EvidenceReference);

/// <summary>Request to approve a risk assessment. The caller must hold <paramref name="Role"/>.</summary>
/// <param name="Role">Role the caller approves in, e.g. <c>PrivacyOfficer</c>.</param>
/// <param name="Comment">Optional comment.</param>
public sealed record RiskApprovalRequest(string Role, string? Comment);

/// <summary>A recorded approval.</summary>
/// <param name="ApproverId">Approver identity.</param>
/// <param name="Role">Role approved in.</param>
/// <param name="Comment">Comment.</param>
/// <param name="ApprovedAt">Approval time.</param>
public sealed record RiskApprovalDto(string ApproverId, string Role, string? Comment, DateTimeOffset ApprovedAt);

/// <summary>A risk assessment as returned by the API.</summary>
/// <param name="Id">Assessment id.</param>
/// <param name="AgentId">Assessed agent.</param>
/// <param name="Tier">Assessed tier.</param>
/// <param name="AssessorId">Assessor identity.</param>
/// <param name="Summary">Summary.</param>
/// <param name="EvidenceReference">Evidence pointer.</param>
/// <param name="AssessedAt">Assessment time.</param>
/// <param name="Approvals">Recorded approvals.</param>
/// <param name="Axes">Five-axis scores, or <c>null</c> for a legacy declared-tier assessment.</param>
/// <param name="Declaration">Declared action, output impact and channel.</param>
/// <param name="SecurityConfirmedBy">Security reviewer who confirmed the data and action axes.</param>
/// <param name="SecurityConfirmedAt">When.</param>
public sealed record RiskAssessmentResponse(
    Guid Id,
    Guid AgentId,
    int Tier,
    string AssessorId,
    string Summary,
    string? EvidenceReference,
    DateTimeOffset AssessedAt,
    IReadOnlyList<RiskApprovalDto> Approvals,
    RiskAxesDto? Axes = null,
    RiskDeclarationDto? Declaration = null,
    string? SecurityConfirmedBy = null,
    DateTimeOffset? SecurityConfirmedAt = null);

/// <summary>Five-axis risk scores, each 1-4 (ADR-0012).</summary>
/// <param name="Persona">Persona axis.</param>
/// <param name="Data">Data axis.</param>
/// <param name="Action">Action axis.</param>
/// <param name="OutputImpact">Output impact axis.</param>
/// <param name="Channel">Channel axis.</param>
public sealed record RiskAxesDto(int Persona, int Data, int Action, int OutputImpact, int Channel);

/// <summary>Declared values for the axes the registry cannot derive.</summary>
/// <param name="Action"><c>read</c>, <c>write</c> or <c>irreversible</c>.</param>
/// <param name="OutputImpact"><c>none</c>, <c>person</c>, <c>systemOfRecord</c> or <c>externalParty</c>.</param>
/// <param name="Channel"><c>internal</c>, <c>partner</c> or <c>public</c>.</param>
public sealed record RiskDeclarationDto(string Action, string OutputImpact, string Channel);

/// <summary>
/// Request for a five-axis risk assessment (GV-G11). The registry computes the persona and data axes from the agent's
/// latest contract and declared categories; the proposer may raise them, and declares the other three.
/// </summary>
/// <param name="Declaration">Declared action, output impact and channel.</param>
/// <param name="Persona">Persona axis, to raise the computed score.</param>
/// <param name="Data">Data axis, to raise the computed score.</param>
/// <param name="Summary">Rationale.</param>
/// <param name="EvidenceReference">Evidence link.</param>
public sealed record FiveAxisAssessmentRequest(RiskDeclarationDto Declaration, int? Persona, int? Data, string Summary, string? EvidenceReference);

/// <summary>Request to record an attestation of an agent identity. The caller is recorded as the attester.</summary>
/// <param name="Method">Attestation method, e.g. <c>workload-identity-federation</c>.</param>
/// <param name="Subject">Attested identity principal; must match one of the agent's environments.</param>
/// <param name="EvidenceReference">Pointer to the evidence.</param>
/// <param name="ExpiresAt">Expiry time.</param>
public sealed record AttestationRequest(string Method, string Subject, string EvidenceReference, DateTimeOffset ExpiresAt);

/// <summary>An attestation as returned by the API.</summary>
/// <param name="Id">Attestation id.</param>
/// <param name="AgentId">Attested agent.</param>
/// <param name="Method">Method.</param>
/// <param name="Subject">Attested principal.</param>
/// <param name="AttesterId">Attester identity.</param>
/// <param name="EvidenceReference">Evidence pointer.</param>
/// <param name="AttestedAt">Attestation time.</param>
/// <param name="ExpiresAt">Expiry time.</param>
public sealed record AttestationResponse(
    Guid Id,
    Guid AgentId,
    string Method,
    string Subject,
    string AttesterId,
    string EvidenceReference,
    DateTimeOffset AttestedAt,
    DateTimeOffset ExpiresAt);
