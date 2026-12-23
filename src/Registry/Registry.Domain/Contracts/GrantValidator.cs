using Registry.Domain.Catalog;
using Registry.Domain.Common;
using Registry.Domain.Compliance;

namespace Registry.Domain.Contracts;

/// <summary>
/// Validates contract grants against the active compliance vocabulary and the catalog, so a contract can only grant
/// real capabilities (tools, prompts, resources), to real personas, with every data class the capability touches
/// explicitly acknowledged.
/// </summary>
public static class GrantValidator
{
    /// <summary>
    /// Normalizes and validates grants.
    /// </summary>
    /// <param name="grants">Grants to check.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <param name="references">Catalog servers and personas the grants reference.</param>
    /// <param name="now">Evaluation time (persona review dates).</param>
    /// <returns>Normalized grants (trimmed, sorted data classes).</returns>
    /// <exception cref="DomainRuleException">With every invalid grant listed.</exception>
    public static IReadOnlyList<ContractGrant> Validate(
        IReadOnlyList<ContractGrant> grants,
        ComplianceContext compliance,
        GrantReferences references,
        DateTimeOffset now)
    {
        var violations = new List<GuardViolation>();
        if (grants.Count == 0)
        {
            violations.Add(new GuardViolation("contract.no_grants", "A contract must contain at least one grant."));
        }

        var normalized = grants.Select(g => g with
        {
            Persona = g.Persona.Trim(),
            ServerKey = g.ServerKey.Trim(),
            ToolName = g.ToolName.Trim(),
            DataClasses = TextSets.Normalize(g.DataClasses),
        }).ToList();

        foreach (var grant in normalized)
        {
            violations.AddRange(CheckPersona(grant, compliance, references, now));
            violations.AddRange(Check(grant, references.Servers, compliance));
        }

        foreach (var duplicate in normalized.GroupBy(g => (g.Persona, g.ServerKey, g.Kind, g.ToolName)).Where(g => g.Count() > 1))
        {
            violations.Add(new GuardViolation("contract.grant_duplicate", $"Grant {Describe(duplicate.First())} appears more than once."));
        }

        DomainRuleException.ThrowIfAny(violations);
        return normalized;
    }

    /// <summary>
    /// Refuses grants over regulated data in a category the agent does not declare: the agent's approval, assessment
    /// and vendor agreements were judged against its declared categories, so a grant may not reach past them.
    /// </summary>
    /// <param name="grants">Grants to check.</param>
    /// <param name="declaredCategories">Categories the agent declares.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <returns>One violation per grant and undeclared regulated category.</returns>
    public static IReadOnlyList<GuardViolation> UndeclaredCategories(IEnumerable<ContractGrant> grants, IReadOnlyCollection<string> declaredCategories, ComplianceContext compliance) =>
        [.. grants.SelectMany(g => RegulatedCategories(g, compliance)
            .Where(c => !declaredCategories.Contains(c, StringComparer.Ordinal))
            .Select(c => new GuardViolation("contract.category_not_declared", $"Grant {Describe(g)} reaches {c} data, which the agent does not declare.")))];

    /// <summary>
    /// Returns the regulated categories a grant's data classes belong to.
    /// </summary>
    private static IEnumerable<string> RegulatedCategories(ContractGrant grant, ComplianceContext compliance) =>
        grant.DataClasses
            .Select(c => compliance.DataClasses.TryGetValue(c, out var dataClass) ? dataClass.Category : null)
            .OfType<string>()
            .Where(compliance.IsRegulated)
            .Distinct(StringComparer.Ordinal);

    /// <summary>
    /// Returns the violations for a single grant.
    /// </summary>
    private static IEnumerable<GuardViolation> Check(ContractGrant grant, IReadOnlyDictionary<string, McpServer> servers, ComplianceContext compliance)
    {
        if (grant.CallsPerMinute is < 1)
        {
            yield return new GuardViolation("contract.rate_invalid", $"Grant {Describe(grant)} must allow at least one call per minute.");
        }

        if (!servers.TryGetValue(grant.ServerKey, out var server) || server.Status == ServerStatus.Retired)
        {
            yield return new GuardViolation("contract.server_not_found", $"Server '{grant.ServerKey}' is not in the catalog.");
            yield break;
        }

        var capability = server.Find(grant.Kind, grant.ToolName);
        if (capability is null)
        {
            var label = CapabilityRules.Label(grant.Kind);
            yield return new GuardViolation($"contract.{label}_not_found", $"The {label} '{grant.ToolName}' is not registered on '{grant.ServerKey}'.");
            yield break;
        }

        if (grant.CaptureContent && capability.SensitiveCategories(compliance).Any(compliance.IsRegulated))
        {
            yield return new GuardViolation("contract.capture_regulated", $"Grant {Describe(grant)} may not capture content: the capability touches regulated data.");
        }

        if (!TextSets.SameSequence(grant.DataClasses, capability.DataClasses))
        {
            yield return new GuardViolation(
                "contract.data_classes_mismatch",
                $"Grant {Describe(grant)} must acknowledge exactly the {CapabilityRules.Label(grant.Kind)}'s data classes: [{string.Join(", ", capability.DataClasses)}].");
        }
    }

    /// <summary>
    /// Checks the grant's persona (ADR-0012 decision 1): registered and usable, allowed to reach every regulated
    /// category the grant's data classes belong to, and assured at least as the active profiles require for them.
    /// </summary>
    private static IEnumerable<GuardViolation> CheckPersona(ContractGrant grant, ComplianceContext compliance, GrantReferences references, DateTimeOffset now)
    {
        if (!references.Personas.TryGetValue(grant.Persona, out var persona))
        {
            yield return new GuardViolation("compliance.unknown_persona", $"Persona '{grant.Persona}' is not registered.");
            yield break;
        }

        if (!persona.IsUsableAt(now, compliance.Lifecycle.PersonaGrace))
        {
            yield return new GuardViolation("persona.not_usable", $"Persona '{persona.Id}' is reserved or overdue for review.");
        }

        foreach (var category in RegulatedCategories(grant, compliance))
        {
            if (!persona.RegulatedCategories.Contains(category, StringComparer.Ordinal))
            {
                yield return new GuardViolation("persona.category_not_allowed", $"Persona '{persona.Id}' may not be granted {category} data (grant {Describe(grant)}).");
            }
            else if (compliance.AssuranceRequirements.TryGetValue(category, out var required) && persona.Assurance?.Meets(required) != true)
            {
                yield return new GuardViolation(
                    "persona.assurance_insufficient",
                    $"Persona '{persona.Id}' must be assured at IAL{required.Ial}/AAL{required.Aal}/FAL{required.Fal} or above for {category} data.");
            }
        }
    }

    /// <summary>
    /// Formats a grant for messages.
    /// </summary>
    private static string Describe(ContractGrant grant) => $"{grant.Persona} -> {CapabilityRules.Label(grant.Kind)} {grant.ServerKey}/{grant.ToolName}";
}
