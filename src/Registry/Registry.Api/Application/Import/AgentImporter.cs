using Registry.Api.Controls;
using Registry.Domain.Agents;
using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application.Import;

/// <summary>
/// Upserts agents from an import document. New agents are registered in Draft; existing agents follow the same
/// update rules as the API (material changes only in Draft).
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="lookup">Natural-key indexes.</param>
/// <param name="compliance">Composed compliance rules.</param>
/// <param name="now">Import time.</param>
/// <param name="classControl">The agent-class control.</param>
/// <param name="actorId">Importing principal, recorded as each new agent's registrant.</param>
/// <param name="classCrossing">The class-limits control.</param>
/// <param name="catalogKeys">Server keys registered in the catalog.</param>
internal sealed class AgentImporter(
    RegistryDbContext db, ImportLookup lookup, ComplianceContext compliance, DateTimeOffset now, AgentClassControl classControl, string actorId,
    ClassCrossingControl classCrossing, IReadOnlySet<string> catalogKeys)
{
    /// <summary>
    /// Creates or updates an agent matched by external key.
    /// </summary>
    /// <param name="item">Imported agent.</param>
    /// <returns>The outcome.</returns>
    public ImportOutcome Apply(AgentImport item)
    {
        var definition = ToDefinition(item);
        classCrossing.Apply(item.ExternalKey.Trim(), ClassCrossingRules.ForRegistration(
            definition.Class ?? AgentClassRules.For(definition.CreatedVia), definition.RiskTier, definition.SensitiveDataCategories,
            definition.Connectors.Select(c => c.McpServerKey.Trim()), catalogKeys, compliance));
        RefuseTakenPrincipals(item.ExternalKey.Trim(), definition);
        if (lookup.AgentsByKey.TryGetValue(item.ExternalKey.Trim(), out var existing))
        {
            var kept = definition with { Environments = [.. definition.Environments.Select(e => KnownIdentity(existing, e))] };
            return ImportSection.FromChange(existing.Update(kept, compliance, now, classControl.Enforces(existing.ExternalKey, kept)));
        }

        var agent = Agent.Register(item.ExternalKey, definition, compliance, now, classControl.Enforces(item.ExternalKey.Trim(), definition), actorId);
        db.Agents.Add(agent);
        lookup.AgentsByKey[agent.ExternalKey] = agent;
        return ImportOutcome.Created;
    }

    /// <summary>
    /// Refuses identity principals another agent (existing or imported earlier in the document) already lists.
    /// </summary>
    private void RefuseTakenPrincipals(string externalKey, AgentDefinition definition)
    {
        var principals = definition.Environments.Select(e => e.IdentityPrincipalId.Trim()).ToHashSet(StringComparer.Ordinal);
        DomainRuleException.ThrowIfAny([.. lookup.AgentsByKey.Values
            .Where(a => a.ExternalKey != externalKey)
            .SelectMany(a => a.Environments.Select(e => e.IdentityPrincipalId))
            .Where(principals.Contains)
            .Distinct(StringComparer.Ordinal)
            .Select(p => new GuardViolation("agent.principal_taken", $"Identity principal '{p}' is registered to another agent."))]);
    }

    /// <summary>
    /// Returns the registered details of an identity the agent already has (provider, credential kind, boundary tags,
    /// sponsor), which the import format does not carry, so re-importing does not change them.
    /// </summary>
    private static AgentEnvironment KnownIdentity(Agent agent, AgentEnvironment imported) =>
        agent.Environments.FirstOrDefault(i => i.EnvironmentType == imported.EnvironmentType && i.IdentityPrincipalId == imported.IdentityPrincipalId.Trim())?.ToEnvironment() ?? imported;

    /// <summary>
    /// Resolves natural-key references and parses enum text into a domain definition.
    /// </summary>
    private AgentDefinition ToDefinition(AgentImport item) => new(
        item.Name,
        lookup.SponsorId(item.SponsorEmail),
        lookup.OptionalPersonId(item.OperatorEmail, "operator"),
        lookup.OptionalPersonId(item.ReviewerEmail, "reviewer"),
        item.Class is null ? null : EnumText.Parse<AgentClass>(item.Class, "class"),
        item.RiskTier,
        item.SensitiveDataCategories,
        lookup.ThemeId(item.Theme),
        EnumText.Parse<CreatedVia>(item.CreatedVia, "createdVia"),
        item.RegistrationCommit,
        item.Environments
            .Select(e => new AgentEnvironment(EnumText.Parse<EnvironmentType>(e.Type, "environmentType"), e.IdentityPrincipalId))
            .ToList(),
        item.ModelsUsed.Select(m => new ModelUsed(lookup.VendorId(m.Vendor), m.ModelId)).ToList(),
        item.Connectors
            .Select(c => new Connector(
                c.McpServerKey,
                string.IsNullOrWhiteSpace(c.Vendor) ? null : lookup.VendorId(c.Vendor),
                c.SdkVersion,
                c.ScaffoldVersion))
            .ToList());
}
