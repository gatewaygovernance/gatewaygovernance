using Registry.Domain.Attestations;
using Registry.Domain.Compliance;
using Registry.Domain.Risk;
using Registry.Domain.Vendors;

namespace Registry.Domain.Agents;

/// <summary>
/// Everything the lifecycle guards need to evaluate an agent, loaded by the application layer.
/// </summary>
/// <param name="Compliance">Composed compliance rules.</param>
/// <param name="LatestAssessment">The agent's most recent risk assessment, or <c>null</c>.</param>
/// <param name="Attestations">The agent's attestations.</param>
/// <param name="Vendors">Vendors referenced by the agent, keyed by id.</param>
/// <param name="Now">Evaluation time.</param>
/// <param name="ActorId">Principal requesting the transition, for separation of duties.</param>
/// <param name="ActorPersonId">The person record of that principal, if one matches its subject.</param>
public sealed record GuardContext(
    ComplianceContext Compliance,
    RiskAssessment? LatestAssessment,
    IReadOnlyCollection<Attestation> Attestations,
    IReadOnlyDictionary<Guid, Vendor> Vendors,
    DateTimeOffset Now,
    string? ActorId = null,
    Guid? ActorPersonId = null)
{
    /// <summary>
    /// Evaluation day used for agreement terms.
    /// </summary>
    public DateOnly Today => DateOnly.FromDateTime(Now.UtcDateTime);
}
