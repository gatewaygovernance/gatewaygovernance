using Registry.Contracts.AccessContracts;
using Registry.Domain.Catalog;
using Registry.Domain.Common;
using Registry.Domain.Contracts;
using DomainStatus = Registry.Domain.Contracts.ContractStatus;

namespace Registry.Api.Mapping;

/// <summary>
/// Maps access contracts between the API contracts and the domain.
/// </summary>
public static class ContractMapper
{
    /// <summary>
    /// Converts a terms request into domain terms.
    /// </summary>
    /// <param name="request">API request.</param>
    /// <returns>Domain terms.</returns>
    public static ContractTerms ToTerms(this ContractTermsRequest request) => new(
        (request.Grants ?? []).Select(g => g.ToGrant()).ToList(),
        request.EffectiveFrom,
        request.ExpiresAt,
        request.AgentCallsPerMinute,
        request.ShadowUntil,
        (request.Budgets ?? []).Select(b => new ContractBudget(b.Persona, b.TokensPerDay, b.SpendPerMonth, b.Currency)).ToList(),
        (request.Handoff ?? []).Select(r => new ContractHandoffRoute(r.Persona, r.Role, r.Channel, r.AckMinutes, r.Fallback, r.TranscriptAllowed, r.RealTime)).ToList());

    /// <summary>
    /// Maps a grant to its DTO.
    /// </summary>
    /// <param name="grant">Domain grant.</param>
    /// <returns>The DTO.</returns>
    public static ContractGrantDto ToDto(this ContractGrant grant) =>
        new(grant.Persona, grant.ServerKey, grant.ToolName, grant.DataClasses, grant.CallsPerMinute, CapabilityRules.Label(grant.Kind), grant.CaptureContent);

    /// <summary>
    /// Maps a grant DTO to a domain grant.
    /// </summary>
    /// <param name="dto">Grant DTO.</param>
    /// <returns>The grant.</returns>
    /// <exception cref="DomainRuleException"><c>contract.kind_invalid</c> for an unknown kind.</exception>
    public static ContractGrant ToGrant(this ContractGrantDto dto) =>
        new(dto.Persona, dto.ServerKey, dto.ToolName, dto.DataClasses ?? [], dto.CallsPerMinute, ParseKind(dto.Kind), dto.CaptureContent);

    /// <summary>
    /// Parses a capability kind (<c>tool</c> when absent).
    /// </summary>
    /// <param name="kind">Kind text.</param>
    /// <returns>The kind.</returns>
    /// <exception cref="DomainRuleException"><c>contract.kind_invalid</c> for an unknown kind.</exception>
    public static CapabilityKind ParseKind(string? kind) =>
        string.IsNullOrWhiteSpace(kind) ? CapabilityKind.Tool
        : Enum.TryParse<CapabilityKind>(kind, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) ? parsed
        : throw new DomainRuleException("contract.kind_invalid", $"Capability kind '{kind}' must be tool, prompt or resource.");

    /// <summary>
    /// Maps a contract version to its response.
    /// </summary>
    /// <param name="contract">Domain contract.</param>
    /// <param name="now">Evaluation time for <c>isEnforceable</c>.</param>
    /// <returns>The API response.</returns>
    public static AccessContractResponse ToResponse(this AccessContract contract, DateTimeOffset now) => new(
        contract.Id,
        contract.AgentId,
        contract.Version,
        EnumMapper.Map<Contracts.AccessContracts.ContractStatus>(contract.Status),
        contract.EffectiveFrom,
        contract.ExpiresAt,
        contract.AgentCallsPerMinute,
        contract.Grants.Select(ToDto).ToList(),
        contract.SubmittedBy,
        contract.ReviewedBy,
        contract.ApprovedBy,
        contract.IsEnforceableAt(now),
        contract.History.Select(h => new WorkflowStepDto(h.ActorId, h.Action, h.At, h.Comment)).ToList(),
        contract.CreatedAt,
        contract.UpdatedAt,
        contract.ShadowUntil,
        contract.Budgets.Select(b => new ContractBudgetDto(b.Persona, b.TokensPerDay, b.SpendPerMonth, b.Currency)).ToList(),
        contract.HandoffRoutes.Select(r => new ContractHandoffRouteDto(r.Persona, r.Role, r.Channel, r.AckMinutes, r.Fallback, r.TranscriptAllowed, r.RealTime)).ToList());

    /// <summary>
    /// Computes the grant-level difference between two versions (compared by persona, server, tool, data classes and ceiling).
    /// </summary>
    /// <param name="older">Older version.</param>
    /// <param name="newer">Newer version.</param>
    /// <returns>The diff.</returns>
    public static ContractDiffResponse Diff(AccessContract older, AccessContract newer)
    {
        static string Key(ContractGrant g) => $"{g.Persona}|{g.ServerKey}|{g.Kind}|{g.ToolName}|{string.Join(',', g.DataClasses)}|{g.CallsPerMinute}|{g.CaptureContent}";
        var olderKeys = older.Grants.Select(Key).ToHashSet();
        var newerKeys = newer.Grants.Select(Key).ToHashSet();

        return new ContractDiffResponse(
            older.Version,
            newer.Version,
            newer.Grants.Where(g => !olderKeys.Contains(Key(g))).Select(ToDto).ToList(),
            older.Grants.Where(g => !newerKeys.Contains(Key(g))).Select(ToDto).ToList(),
            newer.Grants.Where(g => olderKeys.Contains(Key(g))).Select(ToDto).ToList());
    }

    /// <summary>
    /// Returns whether a status is terminal (no further workflow actions).
    /// </summary>
    /// <param name="status">Status.</param>
    /// <returns><c>true</c> for rejected or revoked.</returns>
    public static bool IsTerminal(DomainStatus status) => status is DomainStatus.Rejected or DomainStatus.Revoked;
}
