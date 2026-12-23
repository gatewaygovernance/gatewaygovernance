using Registry.Contracts.Agents;
using Registry.Domain.Attestations;
using Registry.Domain.Risk;

namespace Registry.Api.Mapping;

/// <summary>
/// Maps approval evidence (risk assessments, attestations) to API responses.
/// </summary>
public static class EvidenceMapper
{
    /// <summary>
    /// Maps a risk assessment and its approvals.
    /// </summary>
    /// <param name="assessment">Domain assessment.</param>
    /// <returns>The API response.</returns>
    public static RiskAssessmentResponse ToResponse(this RiskAssessment assessment) => new(
        assessment.Id,
        assessment.AgentId,
        assessment.Tier,
        assessment.AssessorId,
        assessment.Summary,
        assessment.EvidenceReference,
        assessment.AssessedAt,
        assessment.Approvals.Select(a => new RiskApprovalDto(a.ApproverId, a.Role, a.Comment, a.ApprovedAt)).ToList(),
        assessment.Axes is { } x ? new RiskAxesDto(x.Persona, x.Data, x.Action, x.OutputImpact, x.Channel) : null,
        assessment.Declaration is { } d ? new RiskDeclarationDto(d.Action, d.OutputImpact, d.Channel) : null,
        assessment.SecurityConfirmedBy,
        assessment.SecurityConfirmedAt);

    /// <summary>
    /// Maps an attestation.
    /// </summary>
    /// <param name="attestation">Domain attestation.</param>
    /// <returns>The API response.</returns>
    public static AttestationResponse ToResponse(this Attestation attestation) => new(
        attestation.Id,
        attestation.AgentId,
        attestation.Method,
        attestation.Subject,
        attestation.AttesterId,
        attestation.EvidenceReference,
        attestation.AttestedAt,
        attestation.ExpiresAt);
}
