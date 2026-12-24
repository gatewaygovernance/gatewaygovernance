namespace LlmGateway.Budgets;

/// <summary>
/// One budget counter a call draws on.
/// </summary>
/// <param name="Key">Counter key: agent, persona, measure and calendar window.</param>
/// <param name="Limit">Ceiling for the window.</param>
/// <param name="Amount">Amount this call reserves (worst case) or settles (actual).</param>
public sealed record BudgetLine(string Key, decimal Limit, decimal Amount);

/// <summary>
/// A reservation across every budget that applies to a call.
/// </summary>
/// <param name="Lines">Reserved lines.</param>
/// <param name="UsedBefore">Each counter's use before this call, in line order.</param>
public sealed record BudgetReservation(IReadOnlyList<BudgetLine> Lines, IReadOnlyList<decimal> UsedBefore);

/// <summary>
/// A counter after settlement.
/// </summary>
/// <param name="Key">Counter key.</param>
/// <param name="UsedBefore">Use before the call.</param>
/// <param name="UsedAfter">Use after the call.</param>
/// <param name="Limit">Ceiling.</param>
public sealed record BudgetBalance(string Key, decimal UsedBefore, decimal UsedAfter, decimal Limit)
{
    /// <summary>Utilization after the call (0-1, or more when the reported usage overran the estimate).</summary>
    public double Utilization => Limit <= 0 ? 1 : (double)(UsedAfter / Limit);

    /// <summary>Utilization before the call.</summary>
    public double UtilizationBefore => Limit <= 0 ? 1 : (double)(UsedBefore / Limit);
}

/// <summary>
/// One ledger row: what a call used and cost, for chargeback. Content-free.
/// </summary>
/// <param name="OccurredAt">When the call settled.</param>
/// <param name="AgentId">Agent.</param>
/// <param name="Persona">Caller persona.</param>
/// <param name="Model">Catalog key.</param>
/// <param name="ModelVersion">Catalog version.</param>
/// <param name="Binding">Binding that served it.</param>
/// <param name="InputTokens">Input tokens.</param>
/// <param name="OutputTokens">Output tokens.</param>
/// <param name="CachedInputTokens">Cached input tokens.</param>
/// <param name="Cost">Cost, when the binding is priced.</param>
/// <param name="Currency">Currency of the cost.</param>
/// <param name="TraceId">Trace id.</param>
/// <param name="RequestId">Response id.</param>
public sealed record UsageRecord(
    DateTimeOffset OccurredAt,
    Guid AgentId,
    string Persona,
    string Model,
    string ModelVersion,
    string? Binding,
    long InputTokens,
    long OutputTokens,
    long CachedInputTokens,
    decimal? Cost,
    string? Currency,
    string TraceId,
    string RequestId);

/// <summary>
/// Budget state (budgets). A reservation is atomic and conditional: it succeeds only if every line has room, so
/// concurrent calls cannot overrun a budget together.
/// </summary>
public interface IBudgetStore
{
    /// <summary>
    /// Reserves every line, or none.
    /// </summary>
    /// <param name="lines">Lines, each with its worst-case amount.</param>
    /// <param name="conditional">Whether a line without room refuses the reservation; <c>false</c> records use without refusing (audit).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The reservation, or <c>null</c> when a line has no room.</returns>
    /// <exception cref="BudgetStoreUnavailableException">When the store cannot be reached.</exception>
    Task<BudgetReservation?> ReserveAsync(IReadOnlyList<BudgetLine> lines, bool conditional, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces a reservation with actual use and appends the ledger row.
    /// </summary>
    /// <param name="reservation">The reservation, or <c>null</c> when no budget applied.</param>
    /// <param name="actual">Actual amounts, in reservation line order.</param>
    /// <param name="usage">Ledger row, or <c>null</c> when nothing was used.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The counters after settlement.</returns>
    /// <exception cref="BudgetStoreUnavailableException">When the store cannot be reached.</exception>
    Task<IReadOnlyList<BudgetBalance>> SettleAsync(BudgetReservation? reservation, IReadOnlyList<decimal> actual, UsageRecord? usage, CancellationToken cancellationToken);
}

/// <summary>
/// Raised when the budget store cannot be reached; budgets in enforce then refuses the call.
/// </summary>
/// <param name="message">Message.</param>
/// <param name="inner">Underlying failure.</param>
public sealed class BudgetStoreUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
