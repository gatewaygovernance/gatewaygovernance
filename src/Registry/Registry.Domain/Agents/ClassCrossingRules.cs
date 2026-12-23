using Registry.Domain.Catalog;
using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Domain.Contracts;
using Registry.Domain.Personas;
using Registry.Domain.Risk;

namespace Registry.Domain.Agents;

/// <summary>
/// The class-crossing guard (class-limits, GV-G12): an enterprise agent, built on the low-code path, stays inside what that
/// path is approved for. It holds no regulated data, serves no external persona, calls no writing tool, uses only
/// catalog connectors, and stays at tier 2 or below. Going further means re-registering it as an application agent
/// through the engineering pipeline (agent-class). Application agents are unaffected.
/// </summary>
public static class ClassCrossingRules
{
    /// <summary>Highest risk tier an enterprise agent may hold.</summary>
    public const int MaxEnterpriseTier = 2;

    /// <summary>
    /// Checks an agent's registration.
    /// </summary>
    /// <param name="agentClass">Agent class.</param>
    /// <param name="riskTier">Declared risk tier.</param>
    /// <param name="categories">Declared sensitive data categories.</param>
    /// <param name="connectors">Connector server keys.</param>
    /// <param name="catalogKeys">Server keys registered in the catalog.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <returns>Violations; empty for application agents.</returns>
    public static IReadOnlyList<GuardViolation> ForRegistration(
        AgentClass agentClass, int riskTier, IEnumerable<string> categories, IEnumerable<string> connectors, IReadOnlySet<string> catalogKeys, ComplianceContext compliance)
    {
        if (agentClass != AgentClass.Enterprise) return [];
        var violations = new List<GuardViolation>();
        if (riskTier > MaxEnterpriseTier)
        {
            violations.Add(new GuardViolation("class.enterprise_tier", $"An enterprise agent may be at most tier {MaxEnterpriseTier}; register it as an application agent."));
        }

        foreach (var category in categories.Where(compliance.IsRegulated))
        {
            violations.Add(new GuardViolation("class.enterprise_regulated_data", $"An enterprise agent may not handle regulated data ('{category}')."));
        }

        foreach (var connector in connectors.Where(c => !catalogKeys.Contains(c)))
        {
            violations.Add(new GuardViolation("class.enterprise_non_catalog_connector", $"Connector '{connector}' is not in the catalog; enterprise agents use catalog connectors only."));
        }

        return violations;
    }

    /// <summary>
    /// Checks the grants of a contract for an enterprise agent.
    /// </summary>
    /// <param name="agentClass">Agent class.</param>
    /// <param name="grants">Grants.</param>
    /// <param name="references">Personas and catalog servers.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <returns>Violations; empty for application agents.</returns>
    public static IReadOnlyList<GuardViolation> ForGrants(AgentClass agentClass, IReadOnlyList<ContractGrant> grants, GrantReferences references, ComplianceContext compliance)
    {
        if (agentClass != AgentClass.Enterprise) return [];
        var violations = new List<GuardViolation>();
        foreach (var grant in grants)
        {
            if (!references.Personas.TryGetValue(grant.Persona, out var persona) || persona.Audience == PersonaAudience.External)
            {
                violations.Add(new GuardViolation("class.enterprise_external_persona", $"An enterprise agent may not serve persona '{grant.Persona}' (external or unregistered)."));
            }

            var regulated = grant.DataClasses.Where(c => compliance.DataClasses.TryGetValue(c, out var dataClass) && dataClass.Category is { } category && compliance.IsRegulated(category)).ToList();
            if (regulated.Count > 0)
            {
                violations.Add(new GuardViolation("class.enterprise_regulated_data", $"An enterprise agent may not be granted regulated data ({string.Join(", ", regulated)})."));
            }

            if (RiskAxisCalculator.ActionOf(grant, references) != ToolActions.Read)
            {
                violations.Add(new GuardViolation("class.enterprise_write_tool", $"An enterprise agent may not call writing tool '{grant.ServerKey}/{grant.ToolName}'."));
            }
        }

        return violations;
    }
}
