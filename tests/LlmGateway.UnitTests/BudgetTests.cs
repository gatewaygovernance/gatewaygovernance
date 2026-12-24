using System.Globalization;
using LlmGateway.Budgets;
using LlmGateway.Pipeline.Budgets;
using LlmGateway.Pipeline.Model;
using LlmGateway.Pipeline.Routing;

namespace LlmGateway.UnitTests;

/// <summary>
/// Budget windows, pricing and the conditional reservation (budgets).
/// </summary>
public sealed class BudgetTests
{
    /// <summary>Windows are calendar days and months in the configured zone.</summary>
    [Fact]
    public void Windows_FollowTheCalendarInTheZone()
    {
        var now = DateTimeOffset.Parse("2026-11-30T23:30:00Z", CultureInfo.InvariantCulture);
        var tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

        Assert.Equal(("2026-11-30", "2026-11"), (BudgetMath.Day(now, TimeZoneInfo.Utc), BudgetMath.Month(now, TimeZoneInfo.Utc)));
        Assert.Equal(("2026-12-01", "2026-12"), (BudgetMath.Day(now, tokyo), BudgetMath.Month(now, tokyo)));
        Assert.Equal(TimeSpan.FromMinutes(30), BudgetMath.UntilReset(now, TimeZoneInfo.Utc, monthly: true));
        Assert.Equal(TimeSpan.FromMinutes(30), BudgetMath.UntilReset(now, TimeZoneInfo.Utc, monthly: false));
    }

    /// <summary>Cached input is priced at the cached rate, falling back to the input rate.</summary>
    [Fact]
    public void Cost_PricesCachedInputSeparately()
    {
        var pricing = new BindingPricing { Currency = "USD", InputPer1M = 2m, OutputPer1M = 10m, CachedInputPer1M = 1m };

        Assert.Equal(0.000016m, BudgetMath.Cost(pricing, new TokenUsage(4, 1, 2)));
        Assert.Equal(0.000018m, BudgetMath.Cost(new BindingPricing { Currency = "USD", InputPer1M = 2m, OutputPer1M = 10m }, new TokenUsage(4, 1, 2)));
    }

    /// <summary>A reservation takes every line or none, and settlement replaces the worst case with actual use.</summary>
    [Fact]
    public async Task Reservations_AreAllOrNothing()
    {
        var store = new InMemoryBudgetStore();
        BudgetLine[] lines = [new("a", 100, 60), new("b", 50, 40)];

        var first = await store.ReserveAsync(lines, conditional: true, CancellationToken.None);
        Assert.NotNull(first);
        Assert.Null(await store.ReserveAsync(lines, conditional: true, CancellationToken.None));

        var balances = await store.SettleAsync(first, [10, 5], null, CancellationToken.None);
        Assert.Equal([10m, 5m], balances.Select(b => b.UsedAfter));
        Assert.NotNull(await store.ReserveAsync(lines, conditional: true, CancellationToken.None));
        Assert.NotNull(await store.ReserveAsync(lines, conditional: false, CancellationToken.None));
    }
}
