using Microsoft.AspNetCore.Mvc;
using Observability.Web.Api;
using Registry.Contracts.AccessContracts;
using Registry.Contracts.Agents;
using Registry.Contracts.Controls;
using Registry.Contracts.Reports;

namespace Observability.Web.Pages.Registry;

/// <summary>
/// One agent as the registry holds it: who owns it, what it may call, how it was assessed and what it still misses.
/// </summary>
/// <param name="registry">The registry.</param>
/// <param name="clock">Clock.</param>
public sealed class AgentModel(RegistryClient registry, TimeProvider clock) : RegistryPage(registry, clock)
{
    private IReadOnlyDictionary<Guid, string> _people = new Dictionary<Guid, string>();
    private ILookup<string, string> _actors = Array.Empty<string>().ToLookup(a => a);

    /// <summary>The agent.</summary>
    public AgentResponse? Agent { get; private set; }

    /// <summary>Every contract version, newest first.</summary>
    public IReadOnlyList<AccessContractResponse>? Contracts { get; private set; }

    /// <summary>The contract whose terms are shown: the one in force, else the newest.</summary>
    public AccessContractResponse? Shown => Contracts?.FirstOrDefault(c => c.IsEnforceable) ?? Contracts?.FirstOrDefault();

    /// <summary>Risk assessments, newest first.</summary>
    public IReadOnlyList<RiskAssessmentResponse>? Assessments { get; private set; }

    /// <summary>Identity attestations.</summary>
    public IReadOnlyList<AttestationResponse>? Attestations { get; private set; }

    /// <summary>Control exceptions made for this agent.</summary>
    public IReadOnlyList<ControlExceptionResponse>? Exceptions { get; private set; }

    /// <summary>What the agent misses for its next state, or to stay active.</summary>
    public IReadOnlyList<BlockerDto>? Blockers { get; private set; }

    /// <summary>
    /// A person's name.
    /// </summary>
    /// <param name="id">Person, if any.</param>
    /// <returns>The name, or a dash.</returns>
    public string Person(Guid? id) => id is { } person ? _people.GetValueOrDefault(person, RegistryFormat.None) : RegistryFormat.None;

    /// <summary>
    /// Who took a step: the name of the one person record with that sign-in identity, else the identity itself.
    /// </summary>
    /// <param name="subject">Sign-in identity recorded with the step.</param>
    /// <returns>The name or the identity.</returns>
    public string Actor(string subject) => _actors[subject].ToList() is [var name] ? name : subject;

    /// <summary>
    /// Loads the agent.
    /// </summary>
    /// <param name="id">Agent.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page.</returns>
    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        var agent = await Registry.AgentAsync(id, cancellationToken);
        if (!agent.Ok) return Failed(agent);

        var contracts = Registry.ContractsAsync(id, cancellationToken);
        var assessments = Registry.AssessmentsAsync(id, cancellationToken);
        var attestations = Registry.AttestationsAsync(id, cancellationToken);
        var exceptions = Registry.ExceptionsAsync(cancellationToken);
        var completeness = Registry.CompletenessAsync(cancellationToken);
        var people = Registry.PeopleAsync(cancellationToken);

        Agent = agent.Value!;
        Contracts = await OrProblem(contracts);
        Assessments = (await OrProblem(assessments))?.OrderByDescending(r => r.AssessedAt).ToList();
        Attestations = await OrProblem(attestations);
        Exceptions = (await OrProblem(exceptions))?.Where(x => x.TargetKind == "agents" && x.TargetName == Agent.ExternalKey).ToList();
        Blockers = (await OrProblem(completeness))?.Agents.FirstOrDefault(r => r.AgentId == id)?.Blockers;
        if (await OrProblem(people) is { } known)
        {
            _people = known.ToDictionary(p => p.Id, p => p.DisplayName);
            _actors = known.Where(p => p.IdentityProviderSubject is not null).ToLookup(p => p.IdentityProviderSubject!, p => p.DisplayName);
        }

        return Page();
    }
}
