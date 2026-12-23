using Microsoft.Extensions.Options;
using Observability.Api.Views;
using Observability.Core.Analytics;
using Observability.Core.Directory;
using Observability.Core.Ingestion;
using Observability.Core.Packs;
using Observability.Core.Storage;
using Platform.Alerts;

namespace Observability.Api.Workers;

/// <summary>
/// Checks every agent against its pack (OB-F07, OB-F08, OB-F10, CP-F05): drift findings and budget burn become alerts
/// routed to the agent's escalation path and sponsor. An agent without a pack gets the standard one first, so a missed
/// onboarding event never leaves an agent unmonitored.
/// </summary>
/// <param name="directory">Registry agents.</param>
/// <param name="store">Store.</param>
/// <param name="views">Signals, cost and drift.</param>
/// <param name="alerts">Alert publisher (de-duplicated per agent and kind).</param>
/// <param name="options">Settings.</param>
/// <param name="clock">Time source.</param>
public sealed class AgentMonitor(IAgentDirectory directory, IObservabilityStore store, AgentViews views, ISponsorAlertPublisher alerts, IOptions<ObservabilityOptions> options, TimeProvider clock)
{
    /// <summary>
    /// Runs one check of every agent.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The alerts raised.</returns>
    public async Task<IReadOnlyList<SponsorAlert>> RunAsync(CancellationToken cancellationToken)
    {
        var raised = new List<SponsorAlert>();
        var packs = (await store.PacksAsync(cancellationToken)).ToDictionary(p => p.AgentId);
        foreach (var listed in await directory.AgentsAsync(cancellationToken))
        {
            if (!packs.TryGetValue(listed.Id, out var pack))
            {
                pack = DashboardPack.Standard(listed.Id, "backfill", clock.GetUtcNow());
                await store.SavePackAsync(pack, onlyIfMissing: true, cancellationToken);
            }

            var agent = await directory.FindAsync(listed.Id, cancellationToken) ?? listed;
            foreach (var finding in await views.DriftAsync(agent.Id, pack, cancellationToken))
                raised.Add(ControlPlaneAlerts.For(agent, ControlPlaneAlerts.Drift(finding.Signal), finding.Severity, finding.Detail, options.Value.RunbookUrl, clock.GetUtcNow()));

            var cost = await views.CostAsync(agent, pack, cancellationToken);
            if (cost.AlertSeverity is { } severity)
            {
                var detail = $"Spent {cost.MonthToDate:0.##} of {cost.Budget:0.##} {cost.Currency} this month; forecast {cost.Forecast:0.##}.";
                raised.Add(ControlPlaneAlerts.For(agent, ControlPlaneAlerts.BudgetBurn, severity, detail, options.Value.RunbookUrl, clock.GetUtcNow()));
            }
        }

        foreach (var alert in raised) await alerts.PublishAsync(alert, cancellationToken);
        return raised;
    }
}
