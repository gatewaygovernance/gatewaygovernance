namespace Registry.Domain.Agents;

/// <summary>
/// The editable description of an agent, used for both registration and updates.
/// </summary>
/// <param name="Name">Display name.</param>
/// <param name="SponsorId">Accountable sponsor.</param>
/// <param name="OperatorId">Day-to-day operator, if assigned.</param>
/// <param name="ReviewerId">Periodic access reviewer, if assigned.</param>
/// <param name="Class">Agent classification; optional, because the creation path assigns it (agent-class). A value that contradicts <paramref name="CreatedVia"/> is refused.</param>
/// <param name="RiskTier">Risk tier 1 (lowest) to 4 (highest).</param>
/// <param name="SensitiveDataCategories">Sensitive data category ids the agent touches.</param>
/// <param name="BusinessThemeId">Business theme for reporting.</param>
/// <param name="CreatedVia">Creation path.</param>
/// <param name="RegistrationCommit">Git commit that registered or last changed the agent.</param>
/// <param name="Environments">Environments and identity principals.</param>
/// <param name="ModelsUsed">Models the agent uses.</param>
/// <param name="Connectors">MCP connectors the agent uses.</param>
/// <param name="Purpose">What the agent is for.</param>
/// <param name="Audience">Who it serves: <c>internal</c>, <c>partner</c> or <c>public</c>.</param>
/// <param name="Escalation">Alert routes by severity (ADR-0016 decision 3).</param>
/// <param name="Runtime">Runtime stack: SDK, framework (as scaffold) and MCP revision (ADR-0016 decision 8).</param>
public sealed record AgentDefinition(
    string Name,
    Guid SponsorId,
    Guid? OperatorId,
    Guid? ReviewerId,
    AgentClass? Class,
    int RiskTier,
    IReadOnlyList<string> SensitiveDataCategories,
    Guid BusinessThemeId,
    CreatedVia CreatedVia,
    string? RegistrationCommit,
    IReadOnlyList<AgentEnvironment> Environments,
    IReadOnlyList<ModelUsed> ModelsUsed,
    IReadOnlyList<Connector> Connectors,
    string? Purpose = null,
    string? Audience = null,
    IReadOnlyList<EscalationRoute>? Escalation = null,
    Registry.Domain.Catalog.ServerStack? Runtime = null)
{
    /// <summary>
    /// Every vendor referenced by the agent's models and connectors.
    /// </summary>
    public IReadOnlySet<Guid> VendorIds =>
        ModelsUsed.Select(m => m.VendorId)
            .Concat(Connectors.Select(c => c.VendorId).OfType<Guid>())
            .ToHashSet();
}
