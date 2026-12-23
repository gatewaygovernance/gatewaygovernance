using LlmGateway.Budgets;
using LlmGateway.Pipeline.Budgets;
using LlmGateway.Pipeline.Controls;
using LlmGateway.Pipeline.Errors;
using LlmGateway.Pipeline.Model;
using LlmGateway.Pipeline.Routing;
using LlmGateway.Pipeline.Telemetry;
using Microsoft.Extensions.Logging;
using Platform.Alerts;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Policy.Client;

namespace LlmGateway.Pipeline.Stages;

/// <summary>
/// budgets (ADR-0017 decision 6): every budget that applies (the agent-wide one and the caller persona's) must fit the
/// call. A call without a subject token runs as the <c>system</c> persona, so when the contract grants or budgets by
/// persona, that persona must be granted or budgeted too (resolved question 3); otherwise leaving the subject token out
/// would escape the persona's budgets. Before the provider call the worst case (estimated input plus the output limit,
/// and its price) is reserved atomically and conditionally against all of them; afterwards the reservation is replaced
/// with what the call cost: the reported usage, the worst case for an answer without usage and for every attempt that
/// timed out (the provider may have run it in full), and the input estimate for a provider fault. Spend is priced at
/// the serving binding's rates when they are in the reservation's currency, and at the reservation's otherwise, so a
/// failover never mixes currencies. A call that never reached a provider releases its reservation, and a ledger row is
/// appended for every charged call. Crossing an alert threshold raises a <c>warn</c> sponsor alert. An unreachable
/// store refuses the call in enforce and is recorded in audit.
/// </summary>
/// <param name="store">Budget store.</param>
/// <param name="controls">The gateway's controls.</param>
/// <param name="alerts">Sponsor alerts.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class BudgetStage(IBudgetStore store, IControls controls, ISponsorAlertPublisher alerts, TimeProvider clock, ILogger<BudgetStage> logger) : ILlmStage
{
    /// <inheritdoc />
    public int Order => StageOrder.Budget;

    /// <inheritdoc />
    public async Task InvokeAsync(LlmContext context, LlmDelegate next)
    {
        var policy = context.RequiredPolicy;
        var now = clock.GetUtcNow();
        var mode = controls.ModeFor(LlmControls.Budgets, policy, now);
        if (mode == ControlMode.Off)
        {
            await next(context);
            return;
        }

        RequireSystemGrant(context, mode);
        var settings = controls.SettingsFor<BudgetSettings>(LlmControls.Budgets) ?? new BudgetSettings();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZone);
        var lines = Lines(context, mode, now, zone, out var monthly);
        var reservation = await ReserveAsync(context, lines, mode, now, zone, monthly);
        try
        {
            await next(context);
        }
        finally
        {
            await SettleAsync(context, reservation, settings, now);
        }
    }

    /// <summary>
    /// Resolved question 3: refuses (enforce) or records (audit) a <c>system</c> call when the contract grants or budgets
    /// by persona but not the <c>system</c> persona.
    /// </summary>
    private static void RequireSystemGrant(LlmContext context, ControlMode mode)
    {
        if (context.RequiredCaller.Persona != LlmCaller.SystemPersona) return;
        var policy = context.RequiredPolicy;
        var budgets = policy.Budgets ?? [];
        var byPersona = policy.Grants.Count > 0 || budgets.Any(b => b.Persona is not null);
        var granted = policy.Grants.Any(g => g.Persona == LlmCaller.SystemPersona) || budgets.Any(b => b.Persona == LlmCaller.SystemPersona);
        if (!byPersona || granted) return;
        if (mode == ControlMode.Enforce)
        {
            throw LlmRejection.Forbidden(LlmReasons.SystemPersonaNotGranted, "Calls without a subject token need a grant or budget for the system persona.");
        }

        context.RecordAuditFinding(LlmControls.Budgets, LlmReasons.SystemPersonaNotGranted);
    }

    /// <summary>
    /// Builds a line per applicable budget measure. A spend budget the binding does not price in its currency is
    /// refused (enforce) or recorded and skipped (audit): the gateway never converts currencies.
    /// </summary>
    private List<BudgetLine> Lines(LlmContext context, ControlMode mode, DateTimeOffset now, TimeZoneInfo zone, out List<bool> monthly)
    {
        var policy = context.RequiredPolicy;
        var persona = context.RequiredCaller.Persona;
        var pricing = context.RequiredRoute.Primary.Pricing;
        var tokens = RateLimitStage.WorstCaseTokens(context);
        var outputLimit = context.Chat?.MaxOutputTokens ?? 0;
        var lines = new List<BudgetLine>();
        monthly = [];
        foreach (var budget in (policy.Budgets ?? []).Where(b => b.Persona is null || b.Persona == persona))
        {
            var scope = $"{policy.AgentId}:{budget.Persona ?? "*"}";
            if (budget.TokensPerDay is { } perDay)
            {
                lines.Add(new BudgetLine($"{scope}:tokens:{BudgetMath.Day(now, zone)}", perDay, tokens));
                monthly.Add(false);
            }

            if (budget.SpendPerMonth is not { } perMonth) continue;
            if (pricing is null || !string.Equals(pricing.Currency, budget.Currency, StringComparison.OrdinalIgnoreCase))
            {
                if (mode == ControlMode.Enforce) throw LlmRejection.Forbidden(LlmReasons.BudgetCurrencyUnpriced, $"The model is not priced in the budget's currency ({budget.Currency}).");
                context.RecordAuditFinding(LlmControls.Budgets, LlmReasons.BudgetCurrencyUnpriced);
                continue;
            }

            var cost = BudgetMath.Cost(pricing, new TokenUsage(tokens - outputLimit, outputLimit));
            lines.Add(new BudgetLine($"{scope}:spend:{budget.Currency!.ToUpperInvariant()}:{BudgetMath.Month(now, zone)}", perMonth, cost));
            monthly.Add(true);
        }

        return lines;
    }

    /// <summary>
    /// Reserves the lines, refusing in enforce when a budget has no room or the store is unreachable.
    /// </summary>
    private async Task<BudgetReservation?> ReserveAsync(LlmContext context, List<BudgetLine> lines, ControlMode mode, DateTimeOffset now, TimeZoneInfo zone, List<bool> monthly)
    {
        if (lines.Count == 0) return null;
        try
        {
            var reservation = await store.ReserveAsync(lines, conditional: mode == ControlMode.Enforce, context.Http.RequestAborted);
            if (reservation is not null)
            {
                if (lines.Where((l, i) => reservation.UsedBefore[i] + l.Amount > l.Limit).Any()) context.RecordAuditFinding(LlmControls.Budgets, LlmReasons.BudgetExhausted);
                return reservation;
            }

            var retry = BudgetMath.UntilReset(now, zone, monthly.Any(m => m));
            await AlertAsync(context, "budget_exhausted", "A call was refused because a budget has no room left.");
            throw LlmRejection.Limited(LlmReasons.BudgetExhausted, "A budget for this agent has no room left in its window.", retry);
        }
        catch (BudgetStoreUnavailableException ex)
        {
            if (mode == ControlMode.Enforce)
            {
                logger.LogError(ex, "Budget store unavailable; refusing the call (trace {TraceId}).", context.TraceId);
                throw LlmRejection.Unavailable(LlmReasons.BudgetUnavailable, "Budgets cannot be checked right now.");
            }

            context.RecordAuditFinding(LlmControls.Budgets, LlmReasons.BudgetUnavailable);
            return null;
        }
    }

    /// <summary>
    /// Replaces the reservation with actual use, appends the ledger row, and alerts on thresholds crossed.
    /// </summary>
    private async Task SettleAsync(LlmContext context, BudgetReservation? reservation, BudgetSettings settings, DateTimeOffset now)
    {
        var charges = Charges(context);
        var reserved = context.Route?.Primary.Pricing;
        var usage = charges.Count == 0 ? null : new TokenUsage(
            charges.Sum(c => c.Usage.InputTokens), charges.Sum(c => c.Usage.OutputTokens), charges.Sum(c => c.Usage.CachedInputTokens));
        decimal? spend = reserved is null || charges.Count == 0 ? null : charges.Sum(c => BudgetMath.Cost(PricingFor(c.Binding, reserved), c.Usage));
        var actual = reservation?.Lines.Select(l => usage is null ? 0m : l.Key.Contains(":spend:", StringComparison.Ordinal)
            ? spend ?? 0m
            : usage.Total).ToList() ?? [];
        var route = context.RequiredRoute;
        var record = usage is null ? null : new UsageRecord(
            now, context.RequiredPolicy.AgentId, context.RequiredCaller.Persona, route.ModelKey, route.Version, context.ServedBy?.Name,
            usage.InputTokens, usage.OutputTokens, usage.CachedInputTokens, spend ?? context.Cost, spend is not null ? reserved?.Currency : context.Cost is null ? null : context.ServedBy?.Pricing?.Currency, context.TraceId, context.RequestId);

        try
        {
            var balances = await store.SettleAsync(reservation, actual, record, CancellationToken.None);
            if (balances.Count == 0) return;
            context.BudgetUtilization = balances.Max(b => b.Utilization);
            foreach (var balance in balances)
            {
                LlmTelemetry.BudgetUtilization.Record(balance.Utilization, new("agent", context.RequiredPolicy.ExternalKey), new("budget", Measure(balance.Key)));
                foreach (var threshold in settings.AlertThresholds.Where(t => balance.UtilizationBefore < t && balance.Utilization >= t))
                {
                    await AlertAsync(context, $"budget_{(int)Math.Round(threshold * 100)}", $"A {Measure(balance.Key)} budget reached {threshold:P0} of its limit.");
                }
            }
        }
        catch (BudgetStoreUnavailableException ex)
        {
            logger.LogError(ex, "Budget settlement failed for trace {TraceId}; the reservation stands.", context.TraceId);
        }
    }

    /// <summary>
    /// What the call cost, per binding attempt: the worst case for each attempt that timed out; then, for the binding
    /// that answered, its reported usage, the worst case when it reported none, or the input estimate when it failed.
    /// </summary>
    private static List<(ProviderBinding? Binding, TokenUsage Usage)> Charges(LlmContext context)
    {
        var outputLimit = context.Chat?.MaxOutputTokens ?? 0;
        var worst = new TokenUsage(RateLimitStage.WorstCaseTokens(context) - outputLimit, outputLimit);
        var charges = context.TimedOutBindings.Select(b => ((ProviderBinding?)b, worst)).ToList();
        if (context.Usage is { } reported)
        {
            charges.Add((context.ServedBy, reported));
        }
        else if (context.ServedBy is { } served && !context.TimedOutBindings.Contains(served))
        {
            var answered = context.Completion is not null || context.Embeddings is not null;
            charges.Add((served, answered ? worst : worst with { OutputTokens = 0 }));
        }

        return charges;
    }

    /// <summary>
    /// A binding's rates when they are in the reservation's currency; the reservation's rates otherwise.
    /// </summary>
    private static BindingPricing PricingFor(ProviderBinding? binding, BindingPricing reserved) =>
        binding?.Pricing is { } pricing && string.Equals(pricing.Currency, reserved.Currency, StringComparison.OrdinalIgnoreCase) ? pricing : reserved;

    /// <summary>
    /// Raises a <c>warn</c> sponsor alert on the agent's route for that severity.
    /// </summary>
    private Task AlertAsync(LlmContext context, string kind, string detail) =>
        alerts.PublishAsync(SponsorAlert.For(context.RequiredPolicy, kind, AlertSeverity.Warn, detail, context.TraceId, clock.GetUtcNow()), CancellationToken.None);

    /// <summary>
    /// The measure a counter key tracks (<c>tokens</c> or <c>spend</c>).
    /// </summary>
    private static string Measure(string key) => key.Contains(":spend:", StringComparison.Ordinal) ? "spend" : "tokens";
}
