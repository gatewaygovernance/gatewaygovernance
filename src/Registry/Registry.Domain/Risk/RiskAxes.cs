using Registry.Domain.Catalog;
using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Domain.Contracts;
using Registry.Domain.Personas;

namespace Registry.Domain.Risk;

/// <summary>
/// Scores on the five risk axes, each 1–4 (GV-G11, ADR-0012 decision 4). The tier is the highest axis.
/// </summary>
/// <param name="Persona">Riskiest granted persona.</param>
/// <param name="Data">Most sensitive data the agent may reach.</param>
/// <param name="Action">Strongest action it can take.</param>
/// <param name="OutputImpact">Where its output lands.</param>
/// <param name="Channel">Who can invoke it.</param>
public sealed record RiskAxisScores(int Persona, int Data, int Action, int OutputImpact, int Channel)
{
    /// <summary>The tier: the highest axis.</summary>
    public int Tier => new[] { Persona, Data, Action, OutputImpact, Channel }.Max();

    /// <summary>
    /// Returns whether every axis is at least the other's.
    /// </summary>
    /// <param name="other">Scores to compare with.</param>
    /// <returns><c>true</c> when no axis is lower.</returns>
    public bool AtLeast(RiskAxisScores other) =>
        Persona >= other.Persona && Data >= other.Data && Action >= other.Action && OutputImpact >= other.OutputImpact && Channel >= other.Channel;

    /// <summary>
    /// Returns the scores after checking each is 1–4.
    /// </summary>
    /// <returns>These scores.</returns>
    public RiskAxisScores Validated() => new(
        Guard.InRange(Persona, 1, 4, "persona"),
        Guard.InRange(Data, 1, 4, "data"),
        Guard.InRange(Action, 1, 4, "action"),
        Guard.InRange(OutputImpact, 1, 4, "outputImpact"),
        Guard.InRange(Channel, 1, 4, "channel"));
}

/// <summary>
/// The values a proposer declares for the axes the registry cannot derive yet (action until tools declare writes in
/// WP5, output impact, channel), as named in the profile's <c>riskAxes</c>.
/// </summary>
/// <param name="Action"><c>read</c>, <c>write</c> or <c>irreversible</c>.</param>
/// <param name="OutputImpact"><c>none</c>, <c>person</c>, <c>systemOfRecord</c> or <c>externalParty</c>.</param>
/// <param name="Channel"><c>internal</c>, <c>partner</c> or <c>public</c>.</param>
public sealed record RiskDeclaration(string Action, string OutputImpact, string Channel);

/// <summary>
/// Derives the persona, data and action axes from what the agent can reach: the personas its grants target, the data
/// classes they cover plus the categories the agent declares, and the strongest action of the granted tools
/// (ADR-0012 decision 4, ADR-0013 decision 1). An assessor may raise these but never lower them.
/// </summary>
public static class RiskAxisCalculator
{
    /// <summary>
    /// Computes the floor scores and scores the declared axes.
    /// </summary>
    /// <param name="grants">Grants of the contract being assessed (empty before the first contract).</param>
    /// <param name="references">Personas and catalog servers the grants refer to.</param>
    /// <param name="declaredCategories">Sensitive data categories the agent declares.</param>
    /// <param name="declaration">Declared action, output impact and channel.</param>
    /// <param name="compliance">Active compliance rules (axis scoring, data classes).</param>
    /// <returns>The computed scores.</returns>
    /// <exception cref="DomainRuleException">When a declared value is not defined by the axis rules.</exception>
    public static RiskAxisScores Compute(
        IReadOnlyList<ContractGrant> grants,
        GrantReferences references,
        IReadOnlyList<string> declaredCategories,
        RiskDeclaration declaration,
        ComplianceContext compliance)
    {
        var rules = compliance.RiskAxes;
        var persona = grants.Select(g => PersonaScore(g, references, rules)).DefaultIfEmpty(1).Max();

        var dataClasses = grants.SelectMany(g => g.DataClasses).Distinct(StringComparer.Ordinal).Select(c => compliance.DataClasses.GetValueOrDefault(c)).OfType<DataClass>().ToList();
        var regulated = declaredCategories.Any(compliance.IsRegulated) || dataClasses.Any(c => c.Category is { } category && compliance.IsRegulated(category));
        var data = dataClasses
            .Select(c => rules.Data.GetValueOrDefault(c.Sensitivity.ToString(), 1))
            .Append(regulated ? RiskAxisRules.Score(rules.Data, RiskAxisRules.Regulated, "data") : 1)
            .Max();

        return new RiskAxisScores(
            persona,
            data,
            grants.Select(g => RiskAxisRules.Score(rules.Action, ActionOf(g, references), "action"))
                .Append(RiskAxisRules.Score(rules.Action, declaration.Action, "action"))
                .Max(),
            RiskAxisRules.Score(rules.OutputImpact, declaration.OutputImpact, "outputImpact"),
            RiskAxisRules.Score(rules.Channel, declaration.Channel, "channel"));
    }

    /// <summary>
    /// Returns a grant's persona-axis score by its persona's audience; an unregistered persona scores as external.
    /// </summary>
    /// <param name="grant">Grant.</param>
    /// <param name="references">Personas the grants refer to.</param>
    /// <param name="rules">Axis scoring rules.</param>
    /// <returns>The score.</returns>
    public static int PersonaScore(ContractGrant grant, GrantReferences references, RiskAxisRules rules) =>
        RiskAxisRules.Score(rules.Persona, references.Personas.TryGetValue(grant.Persona, out var p) ? p.Audience.ToString().ToLowerInvariant() : "external", "persona");

    /// <summary>
    /// Returns the strongest action a grant allows: the granted tool's declared action, <c>read</c> for prompts and
    /// resources, and <c>irreversible</c> for a tool the catalog does not know (worst case).
    /// </summary>
    /// <param name="grant">Grant.</param>
    /// <param name="references">Catalog servers.</param>
    /// <returns>An action value (<see cref="ToolActions"/>).</returns>
    public static string ActionOf(ContractGrant grant, GrantReferences references) =>
        grant.Kind != CapabilityKind.Tool
            ? ToolActions.Read
            : references.Servers.GetValueOrDefault(grant.ServerKey)?.FindTool(grant.ToolName)?.Action ?? ToolActions.Irreversible;

    /// <summary>
    /// Returns the data classes a grant lets the agent change: the granted classes the tool may write.
    /// </summary>
    /// <param name="grant">Grant.</param>
    /// <param name="references">Catalog servers.</param>
    /// <returns>Written data classes.</returns>
    public static IEnumerable<string> WrittenClassesOf(ContractGrant grant, GrantReferences references)
    {
        if (grant.Kind != CapabilityKind.Tool) return [];
        var tool = references.Servers.GetValueOrDefault(grant.ServerKey)?.FindTool(grant.ToolName);
        return tool is null ? grant.DataClasses : grant.DataClasses.Intersect(tool.EffectiveWrittenClasses, StringComparer.Ordinal);
    }
}
