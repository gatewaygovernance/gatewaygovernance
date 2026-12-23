namespace LlmGateway.Budgets;

/// <summary>
/// Budget counters in process memory (<c>Integrations:Budgets: memory</c>): a development escape, refused in
/// production, because a restart resets every budget.
/// </summary>
public sealed class InMemoryBudgetStore : IBudgetStore
{
    private readonly Dictionary<string, decimal> _used = new(StringComparer.Ordinal);
    private readonly List<UsageRecord> _ledger = [];
    private readonly object _gate = new();

    /// <summary>Ledger rows recorded.</summary>
    public IReadOnlyList<UsageRecord> Ledger
    {
        get
        {
            lock (_gate) return [.. _ledger];
        }
    }

    /// <inheritdoc />
    public Task<BudgetReservation?> ReserveAsync(IReadOnlyList<BudgetLine> lines, bool conditional, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var before = lines.Select(l => _used.GetValueOrDefault(l.Key)).ToList();
            if (conditional && lines.Where((l, i) => before[i] + l.Amount > l.Limit).Any()) return Task.FromResult<BudgetReservation?>(null);
            foreach (var line in lines) _used[line.Key] = _used.GetValueOrDefault(line.Key) + line.Amount;
            return Task.FromResult<BudgetReservation?>(new BudgetReservation(lines, before));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<BudgetBalance>> SettleAsync(BudgetReservation? reservation, IReadOnlyList<decimal> actual, UsageRecord? usage, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var balances = new List<BudgetBalance>();
            for (var i = 0; i < (reservation?.Lines.Count ?? 0); i++)
            {
                var line = reservation!.Lines[i];
                var used = Math.Max(0, _used.GetValueOrDefault(line.Key) - line.Amount + actual[i]);
                _used[line.Key] = used;
                balances.Add(new BudgetBalance(line.Key, reservation.UsedBefore[i], used, line.Limit));
            }

            if (usage is not null) _ledger.Add(usage);
            return Task.FromResult<IReadOnlyList<BudgetBalance>>(balances);
        }
    }
}
