using System.Text.RegularExpressions;
using Registry.Domain.Common;

namespace Registry.Domain.Contracts;

/// <summary>
/// A spend or usage ceiling in a contract (LG-02, budgets, ADR-0016 decision 6), for the whole agent or one persona.
/// It changes only through the contract workflow, like rate ceilings.
/// </summary>
/// <param name="Persona">Persona the budget is for; <c>null</c> for the agent as a whole.</param>
/// <param name="TokensPerDay">Model tokens per UTC day.</param>
/// <param name="SpendPerMonth">Spend per calendar month, in <paramref name="Currency"/>.</param>
/// <param name="Currency">ISO 4217 code for <paramref name="SpendPerMonth"/>.</param>
public sealed partial record ContractBudget(string? Persona, long? TokensPerDay, decimal? SpendPerMonth, string? Currency)
{
    /// <summary>
    /// Validates budgets: at least one limit each, positive limits, a currency with every spend limit, and one budget
    /// per persona (and one agent-wide).
    /// </summary>
    /// <param name="budgets">Declared budgets.</param>
    /// <returns>Normalized budgets.</returns>
    /// <exception cref="DomainRuleException">When a budget is invalid or repeated.</exception>
    public static List<ContractBudget> Normalize(IEnumerable<ContractBudget>? budgets)
    {
        var normalized = (budgets ?? []).Select(b =>
        {
            if (b.TokensPerDay is null && b.SpendPerMonth is null) throw new DomainRuleException("contract.budget_empty", "A budget must set tokensPerDay or spendPerMonth.");
            if (b.TokensPerDay is < 1 || b.SpendPerMonth is <= 0) throw new DomainRuleException("contract.budget_invalid", "Budget limits must be positive.");
            var currency = Guard.Optional(b.Currency)?.ToUpperInvariant();
            if (b.SpendPerMonth is not null && (currency is null || !CurrencyPattern().IsMatch(currency)))
            {
                throw new DomainRuleException("contract.budget_currency", "A spend limit needs a three-letter ISO 4217 currency.");
            }

            return new ContractBudget(Guard.Optional(b.Persona), b.TokensPerDay, b.SpendPerMonth, b.SpendPerMonth is null ? null : currency);
        }).ToList();
        if (normalized.GroupBy(b => b.Persona ?? string.Empty).FirstOrDefault(g => g.Count() > 1) is { } duplicate)
        {
            throw new DomainRuleException("contract.budget_duplicate", $"Budget for '{(duplicate.Key.Length == 0 ? "the agent" : duplicate.Key)}' is set more than once.");
        }

        return normalized;
    }

    /// <summary>ISO 4217 alphabetic code.</summary>
    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CurrencyPattern();
}
