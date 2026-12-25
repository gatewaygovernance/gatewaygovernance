using Microsoft.AspNetCore.Mvc;
using Observability.Web.Api;
using Registry.Contracts.Agents;

namespace Observability.Web.Pages.Registry;

/// <summary>
/// The agent inventory: every registered agent with its owner, risk tier and state, filtered by the query.
/// </summary>
/// <param name="registry">The registry.</param>
/// <param name="clock">Clock.</param>
public sealed class IndexModel(RegistryClient registry, TimeProvider clock) : RegistryPage(registry, clock)
{
    /// <summary>Text the name or key must contain.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Q { get; set; }

    /// <summary>Lifecycle state to show.</summary>
    [BindProperty(SupportsGet = true)]
    public LifecycleState? State { get; set; }

    /// <summary>Risk tier to show.</summary>
    [BindProperty(SupportsGet = true)]
    public int? Tier { get; set; }

    /// <summary>Every agent, for the totals.</summary>
    public IReadOnlyList<AgentResponse>? All { get; private set; }

    /// <summary>Agents that match the filter.</summary>
    public IReadOnlyList<AgentResponse> Agents { get; private set; } = [];

    /// <summary>Names of people by id.</summary>
    public IReadOnlyDictionary<Guid, string> People { get; private set; } = new Dictionary<Guid, string>();

    /// <summary>Names of business areas by id.</summary>
    public IReadOnlyDictionary<Guid, string> Themes { get; private set; } = new Dictionary<Guid, string>();

    /// <summary>
    /// Loads the inventory.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page.</returns>
    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var people = Registry.PeopleAsync(cancellationToken);
        var themes = Registry.ThemesAsync(cancellationToken);
        var agents = await Registry.AgentsAsync(cancellationToken);
        if (!agents.Ok) return Failed(agents);

        All = agents.Value!;
        Agents = [.. All.Where(a => (State is null || a.LifecycleState == State) && (Tier is null || a.RiskTier == Tier) && Matches(a))];
        People = (await OrProblem(people))?.ToDictionary(p => p.Id, p => p.DisplayName) ?? [];
        Themes = (await OrProblem(themes))?.ToDictionary(t => t.Id, t => t.Name) ?? [];
        return Page();
    }

    private bool Matches(AgentResponse agent) =>
        string.IsNullOrWhiteSpace(Q)
        || agent.Name.Contains(Q.Trim(), StringComparison.OrdinalIgnoreCase)
        || agent.ExternalKey.Contains(Q.Trim(), StringComparison.OrdinalIgnoreCase);
}
