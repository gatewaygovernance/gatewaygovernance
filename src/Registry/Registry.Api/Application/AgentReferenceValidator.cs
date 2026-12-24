using Microsoft.EntityFrameworkCore;
using Registry.Domain.Agents;
using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application;

/// <summary>
/// Verifies that the people, theme and vendors an agent definition references exist, so callers get a 422 listing
/// every bad reference rather than a foreign-key error.
/// </summary>
/// <param name="db">Registry database context.</param>
public sealed class AgentReferenceValidator(RegistryDbContext db)
{
    /// <summary>
    /// Validates all references in the definition, and that no other agent lists its identity principals.
    /// </summary>
    /// <param name="definition">Agent definition to check.</param>
    /// <param name="agentId">The agent being updated, or <c>null</c> for a registration.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="DomainRuleException">When any reference is missing, the sponsor is inactive, or a principal is taken.</exception>
    public async Task ValidateAsync(AgentDefinition definition, Guid? agentId, CancellationToken cancellationToken)
    {
        var violations = new List<GuardViolation>();
        violations.AddRange(await PrincipalClashesAsync(definition.Environments, agentId, cancellationToken));

        var personIds = new[] { definition.SponsorId, definition.OperatorId, definition.ReviewerId }.OfType<Guid>().Distinct().ToList();
        var people = await db.Persons.Where(p => personIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, cancellationToken);

        if (!people.TryGetValue(definition.SponsorId, out var sponsor) || !sponsor.Active)
        {
            violations.Add(new GuardViolation("reference.sponsor_invalid", "The sponsor must be an existing, active person."));
        }

        AddIfMissing(violations, definition.OperatorId, people.ContainsKey, "reference.operator_not_found", "operator");
        AddIfMissing(violations, definition.ReviewerId, people.ContainsKey, "reference.reviewer_not_found", "reviewer");

        if (!await db.Themes.AnyAsync(t => t.Id == definition.BusinessThemeId, cancellationToken))
        {
            violations.Add(new GuardViolation("reference.theme_not_found", "The business theme does not exist."));
        }

        var vendorIds = definition.VendorIds.ToList();
        var knownVendors = await db.Vendors.Where(v => vendorIds.Contains(v.Id)).Select(v => v.Id).ToListAsync(cancellationToken);
        foreach (var missing in vendorIds.Except(knownVendors))
        {
            violations.Add(new GuardViolation("reference.vendor_not_found", $"Vendor '{missing}' does not exist."));
        }

        DomainRuleException.ThrowIfAny(violations);
    }

    /// <summary>
    /// Refuses identity principals another agent already lists: a principal resolves to exactly one agent's policy.
    /// </summary>
    /// <param name="environments">Identities to check.</param>
    /// <param name="agentId">The agent they belong to, or <c>null</c> for a registration.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="DomainRuleException">When a principal is taken.</exception>
    public async Task ValidatePrincipalsAsync(IEnumerable<AgentEnvironment> environments, Guid? agentId, CancellationToken cancellationToken) =>
        DomainRuleException.ThrowIfAny(await PrincipalClashesAsync(environments, agentId, cancellationToken));

    /// <summary>
    /// Returns a violation per principal that another agent lists.
    /// </summary>
    private async Task<List<GuardViolation>> PrincipalClashesAsync(IEnumerable<AgentEnvironment> environments, Guid? agentId, CancellationToken cancellationToken)
    {
        var principals = environments.Select(e => e.IdentityPrincipalId.Trim()).Distinct(StringComparer.Ordinal).ToList();
        if (principals.Count == 0) return [];
        var self = agentId ?? Guid.Empty;
        var others = await db.Agents.AsNoTracking()
            .Where(a => a.Id != self &&a.Environments.Any(e => principals.Contains(e.IdentityPrincipalId)))
            .ToListAsync(cancellationToken);
        return [.. others.SelectMany(a => a.Environments.Select(e => e.IdentityPrincipalId)).Intersect(principals, StringComparer.Ordinal)
            .Select(p => new GuardViolation("agent.principal_taken", $"Identity principal '{p}' is registered to another agent."))];
    }

    /// <summary>
    /// Returns the class-crossing violations of a definition (class-limits); empty for application agents.
    /// </summary>
    /// <param name="definition">Agent definition.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Violations.</returns>
    public async Task<IReadOnlyList<GuardViolation>> ClassCrossingAsync(AgentDefinition definition, ComplianceContext compliance, CancellationToken cancellationToken)
    {
        var agentClass = definition.Class ?? AgentClassRules.For(definition.CreatedVia);
        if (agentClass != AgentClass.Enterprise) return [];
        var connectors = definition.Connectors.Select(c => c.McpServerKey.Trim()).ToList();
        var known = (await db.McpServers.AsNoTracking().Where(s => connectors.Contains(s.Key)).Select(s => s.Key).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        return ClassCrossingRules.ForRegistration(agentClass, definition.RiskTier, definition.SensitiveDataCategories, connectors, known, compliance);
    }

    /// <summary>
    /// Adds a violation when an optional person reference is set but does not exist.
    /// </summary>
    private static void AddIfMissing(List<GuardViolation> violations, Guid? id, Func<Guid, bool> exists, string code, string role)
    {
        if (id is { } value && !exists(value))
        {
            violations.Add(new GuardViolation(code, $"The {role} '{value}' does not exist."));
        }
    }
}
