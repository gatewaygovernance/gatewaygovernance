using LlmGateway.Pipeline.Model;
using LlmGateway.Pipeline.Routing;

namespace LlmGateway.Pipeline.Budgets;

/// <summary>
/// budgets settings.
/// </summary>
public sealed class BudgetSettings
{
    /// <summary>Time zone of the calendar windows (tokens per day reset at 00:00, spend per month on the 1st).</summary>
    public string TimeZone { get; set; } = "UTC";

    /// <summary>Utilization thresholds that raise a <c>warn</c> sponsor alert when crossed.</summary>
    public List<double> AlertThresholds { get; set; } = [0.8, 1.0];
}

/// <summary>
/// rate-limits settings: per-agent ceilings per minute. A contract's agent-wide ceiling replaces the request default.
/// </summary>
public sealed class RateCeilingSettings
{
    /// <summary>Requests per minute.</summary>
    public int RequestsPerMinute { get; set; } = 600;

    /// <summary>Tokens per minute, counted at the worst case (estimated input plus the output limit).</summary>
    public long TokensPerMinute { get; set; } = 200_000;

    /// <summary>Multiplier applied to both ceilings while the agent is throttled (EP-01).</summary>
    public double ThrottleFactor { get; set; } = 0.1;

    /// <summary>
    /// Ceilings per persona (the subject's persona, or <c>system</c> without one), applied per agent on top of the
    /// agent's own (LG-F02, budgets).
    /// </summary>
    public Dictionary<string, PersonaCeiling> Personas { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// One persona's rate ceilings.
/// </summary>
public sealed class PersonaCeiling
{
    /// <summary>Requests per minute, or <c>null</c> for the agent's ceiling only.</summary>
    public int? RequestsPerMinute { get; set; }

    /// <summary>Tokens per minute, or <c>null</c> for the agent's ceiling only.</summary>
    public long? TokensPerMinute { get; set; }
}

/// <summary>
/// Calendar windows and prices.
/// </summary>
public static class BudgetMath
{
    /// <summary>
    /// The day window key (<c>yyyy-MM-dd</c>) in a time zone.
    /// </summary>
    /// <param name="now">Now.</param>
    /// <param name="zone">Time zone.</param>
    /// <returns>The key.</returns>
    public static string Day(DateTimeOffset now, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(now, zone).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The month window key (<c>yyyy-MM</c>) in a time zone.
    /// </summary>
    /// <param name="now">Now.</param>
    /// <param name="zone">Time zone.</param>
    /// <returns>The key.</returns>
    public static string Month(DateTimeOffset now, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(now, zone).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Time until the next day or month window starts.
    /// </summary>
    /// <param name="now">Now.</param>
    /// <param name="zone">Time zone.</param>
    /// <param name="monthly">Whether the window is monthly.</param>
    /// <returns>The wait.</returns>
    public static TimeSpan UntilReset(DateTimeOffset now, TimeZoneInfo zone, bool monthly)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var start = monthly ? new DateTime(local.Year, local.Month, 1).AddMonths(1) : local.Date.AddDays(1);
        return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(start, DateTimeKind.Unspecified), zone) - now.UtcDateTime;
    }

    /// <summary>
    /// Prices tokens at a binding's rates. Cached input is priced at the cached rate, or the input rate when unset.
    /// </summary>
    /// <param name="pricing">Prices.</param>
    /// <param name="usage">Tokens.</param>
    /// <returns>The cost.</returns>
    public static decimal Cost(BindingPricing pricing, TokenUsage usage)
    {
        var cached = Math.Min(usage.CachedInputTokens, usage.InputTokens);
        return ((usage.InputTokens - cached) * pricing.InputPer1M
                + cached * (pricing.CachedInputPer1M ?? pricing.InputPer1M)
                + usage.OutputTokens * pricing.OutputPer1M) / 1_000_000m;
    }
}
