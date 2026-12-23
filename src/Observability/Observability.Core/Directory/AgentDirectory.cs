using Platform.Policy;

namespace Observability.Core.Directory;

/// <summary>
/// What the control plane needs about an agent from its registry record (OB-I05): grouping, routing and budget. The
/// registry stays the source of truth; this is a cached read.
/// </summary>
/// <param name="Id">Agent id.</param>
/// <param name="Key">External key.</param>
/// <param name="Name">Display name.</param>
/// <param name="SponsorId">Sponsor person id.</param>
/// <param name="EnvironmentSponsors">Per-environment sponsor overrides.</param>
/// <param name="RiskTier">Risk tier.</param>
/// <param name="HandlesRegulatedData">Whether any data category is regulated; such an agent never keeps content.</param>
/// <param name="BusinessThemeId">Business theme id.</param>
/// <param name="BusinessTheme">Business theme name.</param>
/// <param name="Escalation">Alert routes by severity.</param>
/// <param name="MonthlyBudget">Agent-wide monthly spend limit from the in-force contract, if any.</param>
/// <param name="Currency">Budget currency.</param>
public sealed record AgentProfile(
    Guid Id,
    string Key,
    string Name,
    Guid SponsorId,
    IReadOnlyList<Guid> EnvironmentSponsors,
    int RiskTier,
    bool HandlesRegulatedData,
    Guid BusinessThemeId,
    string? BusinessTheme,
    IReadOnlyList<PolicyEscalationRouteDto> Escalation,
    decimal? MonthlyBudget = null,
    string? Currency = null)
{
    /// <summary>
    /// Whether a person sponsors the agent, for the whole agent or one environment.
    /// </summary>
    /// <param name="personId">Person id.</param>
    /// <returns><c>true</c> when they do.</returns>
    public bool IsSponsoredBy(Guid personId) => SponsorId == personId || EnvironmentSponsors.Contains(personId);
}

/// <summary>
/// Reads agents and sponsors from the registry.
/// </summary>
public interface IAgentDirectory
{
    /// <summary>
    /// Every registered agent that is not retired.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Agents.</returns>
    Task<IReadOnlyList<AgentProfile>> AgentsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// One agent, with its in-force budget.
    /// </summary>
    /// <param name="id">Agent id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The agent, or <c>null</c> when not registered.</returns>
    Task<AgentProfile?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// The registry person ids of an identity provider subject (OB-O03 sponsor scoping).
    /// </summary>
    /// <param name="subject">Token subject (<c>oid</c> or <c>sub</c>).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Person ids; empty when the subject has no person record.</returns>
    Task<IReadOnlySet<Guid>> PersonsAsync(string subject, CancellationToken cancellationToken);
}
