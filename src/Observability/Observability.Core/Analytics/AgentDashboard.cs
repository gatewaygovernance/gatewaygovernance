using Observability.Core.Directory;
using Observability.Core.Packs;

namespace Observability.Core.Analytics;

/// <summary>
/// One agent's dashboard (OB-F09): its pack and every panel's data.
/// </summary>
/// <param name="Agent">Registry metadata.</param>
/// <param name="Pack">Pack.</param>
/// <param name="Health">Golden and AI signals over the last 24 hours.</param>
/// <param name="Cost">Cost report.</param>
/// <param name="Drift">Drift findings.</param>
public sealed record AgentDashboard(AgentProfile Agent, DashboardPack Pack, AgentSignals Health, CostReport Cost, IReadOnlyList<DriftFinding> Drift);
