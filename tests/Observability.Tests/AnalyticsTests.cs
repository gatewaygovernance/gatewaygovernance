using Observability.Core.Analytics;
using Observability.Core.Directory;
using Observability.Core.Model;
using Observability.Core.Packs;
using Platform.Alerts;

namespace Observability.Tests;

/// <summary>
/// Signals, cost and drift computations (OB-F06 to OB-F08).
/// </summary>
public sealed class AnalyticsTests
{
    private static readonly AgentProfile Agent = new(Guid.NewGuid(), "claims", "Claims", Guid.NewGuid(), [], 2, false, Guid.NewGuid(), "Claims", [], 300m, "USD");

    /// <summary>Rates come from the raw counts; nothing to measure gives zero, not an error.</summary>
    [Fact]
    public void Signals_AreComputed()
    {
        var counts = new SignalCounts(100, 5, 120, 900, 1500, 1000, 200, 300, 15, 400, 8, 10, 40, 20, 3, 20_000, 5_000, 4.5m);
        var signals = AgentSignals.From(counts, TimeSpan.FromHours(24));
        Assert.Equal(0.05, signals.ErrorRate);
        Assert.Equal(100 / 24d, signals.ThroughputPerHour, 6);
        Assert.Equal(0.02, signals.Saturation);
        Assert.Equal(25_000, signals.Tokens);
        Assert.Equal(0.02, signals.GuardrailBlockRate);
        Assert.Equal(0.05, signals.ToolFailureRate);
        Assert.Equal(0.05, signals.FallbackRate);
        Assert.Equal(0.2, signals.CacheHitRate);
        Assert.Equal(0.03, signals.HandoffRate);
        Assert.Equal(0, AgentSignals.From(new SignalCounts(0, 0, null, null, null, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), TimeSpan.FromHours(1)).ErrorRate);
    }

    /// <summary>The forecast adds the trailing daily burn for the days left; the alert follows the budget (OB-F08).</summary>
    [Fact]
    public void Cost_IsAttributedAndForecast()
    {
        var now = new DateTimeOffset(2026, 11, 21, 0, 0, 0, TimeSpan.Zero);
        var data = new CostData(200m, 70m, new Dictionary<string, decimal> { ["member"] = 200m }, new Dictionary<string, decimal>(), new Dictionary<string, decimal>());

        var report = CostReport.For(Agent, data, now, 0.9);
        Assert.Equal(10m, report.DailyBurn);
        Assert.Equal(300m, report.Forecast);
        Assert.Null(report.AlertSeverity);
        Assert.Equal("Claims", report.UseCase);

        Assert.Equal(AlertSeverity.Warn, CostReport.For(Agent, data with { LastSevenDays = 140m }, now, 0.9).AlertSeverity);
        Assert.Equal(AlertSeverity.Critical, CostReport.For(Agent, data with { MonthToDate = 280m }, now, 0.9).AlertSeverity);
        Assert.Null(CostReport.For(Agent with { MonthlyBudget = null }, data with { MonthToDate = 10_000m }, now, 0.9).AlertSeverity);
    }

    /// <summary>Each drift signal fires past its threshold and stays quiet below the sample minimum (OB-F07).</summary>
    [Fact]
    public void Drift_DetectsEachSignal()
    {
        var baseline = new WindowProfile(
            new Dictionary<string, long> { ["claims_lookup"] = 80, ["eligibility"] = 20 },
            new Dictionary<string, long> { ["finish:stop"] = 95, ["turn:refused"] = 5 },
            200, 100, 1, new HashSet<string> { "version:2026-06-01" }, 0.95, 100);
        var current = new WindowProfile(
            new Dictionary<string, long> { ["claims_lookup"] = 10, ["delete_claim"] = 90 },
            new Dictionary<string, long> { ["finish:stop"] = 40, ["turn:refused"] = 60 },
            600, 100, 20, new HashSet<string> { "version:2026-06-01", "response:claims-model-2026-09-01" }, 0.70, 100);

        var findings = DriftDetector.Compare(baseline, current, new DriftThresholds());
        Assert.Equal(
            [DriftSignals.EvaluationScore, DriftSignals.GuardrailBlockRate, DriftSignals.ToolUsage, DriftSignals.OutputLength, DriftSignals.RefusalDistribution, DriftSignals.ModelChange],
            findings.Select(f => f.Signal));
        Assert.Equal(AlertSeverity.Critical, findings.Single(f => f.Signal == DriftSignals.ModelChange).Severity);

        Assert.Empty(DriftDetector.Compare(baseline, baseline, new DriftThresholds()));
        var quiet = DriftDetector.Compare(baseline, current, new DriftThresholds { MinimumSamples = 1000, AlertOnModelChange = false });
        Assert.Empty(quiet);
    }

    /// <summary>Jensen-Shannon divergence is 0 for equal distributions and 1 for disjoint ones.</summary>
    [Fact]
    public void Divergence_IsBounded()
    {
        var a = new Dictionary<string, long> { ["x"] = 5, ["y"] = 5 };
        Assert.Equal(0, DriftDetector.JensenShannon(a, a), 9);
        Assert.Equal(1, DriftDetector.JensenShannon(new Dictionary<string, long> { ["x"] = 1 }, new Dictionary<string, long> { ["y"] = 1 }), 9);
    }

    /// <summary>Out-of-range thresholds are refused.</summary>
    [Fact]
    public void Thresholds_AreValidated()
    {
        Assert.Empty(new DriftThresholds().Problems());
        Assert.Equal(2, new DriftThresholds { ToolDivergence = 0, MinimumSamples = 0 }.Problems().Count);
    }

    /// <summary>Alerts carry the route for their severity and a runbook link (OB-F10).</summary>
    [Fact]
    public void Alerts_AreRouted()
    {
        var agent = Agent with { Escalation = [new Platform.Policy.PolicyEscalationRouteDto("critical", "platform-oncall", "pager", 5)] };
        var alert = ControlPlaneAlerts.For(agent, ControlPlaneAlerts.Drift(DriftSignals.ModelChange), AlertSeverity.Critical, "changed", "https://runbooks/observability", DateTimeOffset.UtcNow);
        Assert.Equal("platform-oncall", alert.Route?.Role);
        Assert.Equal(agent.SponsorId, alert.SponsorId);
        Assert.Equal("https://runbooks/observability#drift-model-change", alert.Runbook);
        Assert.Null(ControlPlaneAlerts.For(agent, ControlPlaneAlerts.BudgetBurn, AlertSeverity.Warn, "x", "r", DateTimeOffset.UtcNow).Route);
    }
}
