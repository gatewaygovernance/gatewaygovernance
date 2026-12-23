using Registry.Domain.Contracts;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Contracts;

/// <summary>
/// ADR-0016 slice 2: contract budgets need a positive limit, a currency for spend, and one budget per persona.
/// </summary>
public sealed class ContractBudgetTests
{
    /// <summary>Valid budgets normalize; invalid ones are refused.</summary>
    [Fact]
    public void Budgets_AreValidated()
    {
        var budgets = ContractBudget.Normalize([new(null, 1000, null, null), new("member", null, 25m, "eur")]);

        Assert.Equal("EUR", budgets[1].Currency);
        Assertions.ViolatesRule("contract.budget_empty", () => ContractBudget.Normalize([new(null, null, null, null)]));
        Assertions.ViolatesRule("contract.budget_invalid", () => ContractBudget.Normalize([new(null, 0, null, null)]));
        Assertions.ViolatesRule("contract.budget_currency", () => ContractBudget.Normalize([new(null, null, 10m, "dollars")]));
        Assertions.ViolatesRule("contract.budget_duplicate", () => ContractBudget.Normalize([new("member", 10, null, null), new("member", 20, null, null)]));
    }
}
