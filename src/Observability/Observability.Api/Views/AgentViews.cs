using Observability.Core.Analytics;
using Observability.Core.Directory;
using Observability.Core.Packs;
using Observability.Core.Storage;

namespace Observability.Api.Views;

/// <summary>
/// Computes an agent's signals, cost and drift, shared by the dashboard endpoints and the alert monitor.
/// </summary>
/// <param name="store">Store.</param>
/// <param name="clock">Time source.</param>
public sealed class AgentViews(IObservabilityStore store, TimeProvider clock)
{
    /// <summary>The current drift window.</summary>
    public static readonly TimeSpan CurrentWindow = TimeSpan.FromDays(1);

    /// <summary>The baseline drift window, ending where the current one starts.</summary>
    public static readonly TimeSpan BaselineWindow = TimeSpan.FromDays(7);

    /// <summary>
    /// Signals over the last hours.
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="hours">Window in hours.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Signals.</returns>
    public async Task<AgentSignals> SignalsAsync(Guid agentId, int hours, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var window = TimeSpan.FromHours(hours);
        return AgentSignals.From(await store.SignalsAsync(agentId, now - window, now, cancellationToken), window);
    }

    /// <summary>
    /// The cost report.
    /// </summary>
    /// <param name="agent">Agent with its budget.</param>
    /// <param name="pack">Pack, for the critical share.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Report.</returns>
    public async Task<CostReport> CostAsync(AgentProfile agent, DashboardPack pack, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return CostReport.For(agent, await store.CostAsync(agent.Id, now, cancellationToken), now, pack.BudgetCriticalShare);
    }

    /// <summary>
    /// Drift of the last day against the seven days before.
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="pack">Pack, for the thresholds.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Findings.</returns>
    public async Task<IReadOnlyList<DriftFinding>> DriftAsync(Guid agentId, DashboardPack pack, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var split = now - CurrentWindow;
        var baseline = await store.ProfileAsync(agentId, split - BaselineWindow, split, cancellationToken);
        var current = await store.ProfileAsync(agentId, split, now, cancellationToken);
        return DriftDetector.Compare(baseline, current, pack.Drift);
    }

    /// <summary>
    /// The full dashboard.
    /// </summary>
    /// <param name="agent">Agent with its budget.</param>
    /// <param name="pack">Pack.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Dashboard.</returns>
    public async Task<AgentDashboard> DashboardAsync(AgentProfile agent, DashboardPack pack, CancellationToken cancellationToken) =>
        new(agent, pack, await SignalsAsync(agent.Id, 24, cancellationToken), await CostAsync(agent, pack, cancellationToken), await DriftAsync(agent.Id, pack, cancellationToken));
}
