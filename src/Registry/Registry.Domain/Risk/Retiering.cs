using Registry.Domain.Catalog;
using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Domain.Contracts;
using Registry.Domain.Personas;

namespace Registry.Domain.Risk;

/// <summary>
/// Re-tiering (GV-G12, ADR-0012 decision 5, ADR-0013 decision 1): a contract version that widens what the agent can
/// reach compared with its approved contract — a new persona, a new regulated data class, a new writing tool or a new
/// written data class — cannot be approved until a confirmed five-axis assessment, approved under the profile's tier
/// rules, covers the new reach. With no earlier version (never approved, or only revoked ones count as earlier), the
/// first version is held to the agent's declared scope instead: no persona and no tool action above its effective tier.
/// </summary>
public static class Retiering
{
    /// <summary>
    /// Returns why a contract version cannot be approved yet, if it widens reach without a covering assessment.
    /// </summary>
    /// <param name="previous">Grants of the agent's latest approved (or else revoked) version, or <c>null</c> when it has none.</param>
    /// <param name="next">Grants of the version being approved.</param>
    /// <param name="references">Personas and catalog servers the grants refer to.</param>
    /// <param name="declaredCategories">Categories the agent declares.</param>
    /// <param name="declaredTier">The agent's effective tier (<see cref="EffectiveRiskTier"/>), the declared scope of a first version.</param>
    /// <param name="latest">The agent's latest risk assessment, if any.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <returns>Violations; empty when approval may proceed.</returns>
    public static IReadOnlyList<GuardViolation> Evaluate(
        IReadOnlyList<ContractGrant>? previous,
        IReadOnlyList<ContractGrant> next,
        GrantReferences references,
        IReadOnlyList<string> declaredCategories,
        int declaredTier,
        RiskAssessment? latest,
        ComplianceContext compliance)
    {
        var widened = previous is null ? BeyondDeclaredScope(next, references, declaredTier, compliance) : Widening(previous, next, references, compliance);
        if (widened is null) return [];

        if (latest?.Declaration is { } declaration
            && latest.Covers(RiskAxisCalculator.Compute(next, references, declaredCategories, declaration, compliance))
            && latest.IsApprovedUnder(compliance))
        {
            return [];
        }

        return [new GuardViolation("risk.retier_required", $"This version adds {widened}; a confirmed, approved five-axis risk assessment covering it is required first.")];
    }

    /// <summary>
    /// Returns the version a candidate is compared with: the agent's latest approved version, or else its latest revoked
    /// one, so revoking a version does not reopen an ungated first approval.
    /// </summary>
    /// <param name="versions">The agent's other versions.</param>
    /// <returns>The baseline, or <c>null</c> when none was ever approved.</returns>
    public static AccessContract? Baseline(IEnumerable<AccessContract> versions)
    {
        var candidates = versions.Where(c => c.Status is ContractStatus.Approved or ContractStatus.Revoked).ToList();
        return candidates.Where(c => c.Status == ContractStatus.Approved).MaxBy(c => c.Version) ?? candidates.MaxBy(c => c.Version);
    }

    /// <summary>
    /// Describes what a first version reaches beyond the declared scope: personas and tool actions that score above
    /// the agent's effective tier. Regulated data outside the declared categories is refused when drafting.
    /// </summary>
    private static string? BeyondDeclaredScope(IReadOnlyList<ContractGrant> next, GrantReferences references, int declaredTier, ComplianceContext compliance)
    {
        var rules = compliance.RiskAxes;
        var personas = next.Where(g => RiskAxisCalculator.PersonaScore(g, references, rules) > declaredTier).Select(g => g.Persona).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var actions = next.Where(g => RiskAxisRules.Score(rules.Action, RiskAxisCalculator.ActionOf(g, references), "action") > declaredTier)
            .Select(g => $"{g.ServerKey}/{g.ToolName}").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (personas.Count == 0 && actions.Count == 0) return null;

        return string.Join("; ", new[]
        {
            personas.Count > 0 ? $"personas {string.Join(", ", personas)} above the declared tier {declaredTier}" : null,
            actions.Count > 0 ? $"tools {string.Join(", ", actions)} acting above the declared tier {declaredTier}" : null,
        }.OfType<string>());
    }

    /// <summary>
    /// Describes what a version adds over the previous one, or <c>null</c> when it adds nothing.
    /// </summary>
    private static string? Widening(IReadOnlyList<ContractGrant> previous, IReadOnlyList<ContractGrant> next, GrantReferences references, ComplianceContext compliance)
    {
        var addedPersonas = next.Select(g => g.Persona).Except(previous.Select(g => g.Persona), StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var addedRegulated = RegulatedClasses(next, compliance).Except(RegulatedClasses(previous, compliance), StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var addedWriters = WritingTools(next, references).Except(WritingTools(previous, references), StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var addedWritten = WrittenClasses(next, references).Except(WrittenClasses(previous, references), StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (addedPersonas.Count == 0 && addedRegulated.Count == 0 && addedWriters.Count == 0 && addedWritten.Count == 0) return null;

        return string.Join("; ", new[]
        {
            addedPersonas.Count > 0 ? $"personas {string.Join(", ", addedPersonas)}" : null,
            addedRegulated.Count > 0 ? $"regulated data {string.Join(", ", addedRegulated)}" : null,
            addedWriters.Count > 0 ? $"writing tools {string.Join(", ", addedWriters)}" : null,
            addedWritten.Count > 0 ? $"written data {string.Join(", ", addedWritten)}" : null,
        }.OfType<string>());
    }

    /// <summary>
    /// Returns the granted tools that can write, as <c>server/tool</c>.
    /// </summary>
    private static IEnumerable<string> WritingTools(IEnumerable<ContractGrant> grants, GrantReferences references) =>
        grants.Where(g => RiskAxisCalculator.ActionOf(g, references) != ToolActions.Read).Select(g => $"{g.ServerKey}/{g.ToolName}").Distinct(StringComparer.Ordinal);

    /// <summary>
    /// Returns the data classes a set of grants lets the agent change.
    /// </summary>
    private static IEnumerable<string> WrittenClasses(IEnumerable<ContractGrant> grants, GrantReferences references) =>
        grants.SelectMany(g => RiskAxisCalculator.WrittenClassesOf(g, references)).Distinct(StringComparer.Ordinal);

    /// <summary>
    /// Returns the regulated data classes a set of grants covers.
    /// </summary>
    private static IEnumerable<string> RegulatedClasses(IEnumerable<ContractGrant> grants, ComplianceContext compliance) =>
        grants.SelectMany(g => g.DataClasses)
            .Where(c => compliance.DataClasses.TryGetValue(c, out var dataClass) && dataClass.Category is { } category && compliance.IsRegulated(category))
            .Distinct(StringComparer.Ordinal);
}
