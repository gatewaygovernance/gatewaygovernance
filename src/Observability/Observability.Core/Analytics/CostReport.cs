using Observability.Core.Directory;
using Observability.Core.Model;

namespace Observability.Core.Analytics;

/// <summary>
/// An agent's cost report (OB-F08): attribution, burn rate, month-end forecast and the burn alert it calls for.
/// </summary>
/// <param name="AgentId">Agent.</param>
/// <param name="UseCase">Use case (the registry business theme).</param>
/// <param name="MonthToDate">Spend this month.</param>
/// <param name="DailyBurn">Mean daily spend over the last seven days.</param>
/// <param name="Forecast">Month-end forecast.</param>
/// <param name="Budget">Monthly budget from the in-force contract.</param>
/// <param name="Currency">Budget currency.</param>
/// <param name="BudgetUsed">Share of the budget spent.</param>
/// <param name="ByPersona">Spend per persona.</param>
/// <param name="ByModel">Spend per model.</param>
/// <param name="ByTool">Spend per tool.</param>
/// <param name="AlertSeverity">Burn alert severity, or <c>null</c> when within budget.</param>
public sealed record CostReport(
    Guid AgentId,
    string? UseCase,
    decimal MonthToDate,
    decimal DailyBurn,
    decimal Forecast,
    decimal? Budget,
    string? Currency,
    double? BudgetUsed,
    IReadOnlyDictionary<string, decimal> ByPersona,
    IReadOnlyDictionary<string, decimal> ByModel,
    IReadOnlyDictionary<string, decimal> ByTool,
    string? AlertSeverity)
{
    /// <summary>
    /// Builds the report.
    /// </summary>
    /// <param name="agent">Agent with its budget.</param>
    /// <param name="data">Spend.</param>
    /// <param name="now">Current time.</param>
    /// <param name="criticalShare">Share of the budget spent at which the alert is critical.</param>
    /// <returns>The report.</returns>
    public static CostReport For(AgentProfile agent, CostData data, DateTimeOffset now, double criticalShare)
    {
        var daily = data.LastSevenDays / 7m;
        var monthStart = MonthStart(now);
        var remainingDays = (decimal)(monthStart.AddMonths(1) - now).TotalDays;
        var forecast = data.MonthToDate + daily * remainingDays;
        var used = agent.MonthlyBudget is > 0 ? (double)(data.MonthToDate / agent.MonthlyBudget.Value) : (double?)null;
        string? severity = null;
        if (agent.MonthlyBudget is { } budget)
        {
            if (used >= criticalShare) severity = Platform.Alerts.AlertSeverity.Critical;
            else if (forecast > budget) severity = Platform.Alerts.AlertSeverity.Warn;
        }

        return new CostReport(agent.Id, agent.BusinessTheme, data.MonthToDate, decimal.Round(daily, 4), decimal.Round(forecast, 4), agent.MonthlyBudget, agent.Currency,
            used, data.ByPersona, data.ByModel, data.ByTool, severity);
    }

    /// <summary>
    /// Start of the UTC month.
    /// </summary>
    /// <param name="now">Current time.</param>
    /// <returns>Month start.</returns>
    public static DateTimeOffset MonthStart(DateTimeOffset now) => new(now.UtcDateTime.Year, now.UtcDateTime.Month, 1, 0, 0, 0, TimeSpan.Zero);
}
