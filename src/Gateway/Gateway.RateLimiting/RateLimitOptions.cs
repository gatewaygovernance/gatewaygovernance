namespace Gateway.RateLimiting;

/// <summary>
/// Rate ceilings and breach handling, bound from <c>RateLimiting</c>. Contract values (agent-wide and per-grant
/// ceilings) take precedence over these defaults.
/// </summary>
public sealed class RateLimitOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "RateLimiting";

    /// <summary>Default agent-wide ceiling (calls per minute).</summary>
    public int DefaultAgentCallsPerMinute { get; set; } = 600;

    /// <summary>Default per-tool ceiling (calls per minute).</summary>
    public int DefaultToolCallsPerMinute { get; set; } = 120;

    /// <summary>Multiplier applied to ceilings while an agent is throttled.</summary>
    public double ThrottleFactor { get; set; } = 0.1;

    /// <summary>Breaches within <see cref="BreachWindow"/> that auto-suspend the agent (0 disables auto-suspend).</summary>
    public int AutoSuspendAfterBreaches { get; set; } = 5;

    /// <summary>Window over which breaches are counted.</summary>
    public TimeSpan BreachWindow { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How long an automatic suspension lasts.</summary>
    public TimeSpan AutoSuspendDuration { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Applies the throttle factor to a ceiling (never below one call).
    /// </summary>
    /// <param name="ceiling">Normal ceiling.</param>
    /// <param name="throttled">Whether the agent is throttled.</param>
    /// <returns>The effective ceiling.</returns>
    public int Effective(int ceiling, bool throttled) => throttled ? Math.Max(1, (int)(ceiling * ThrottleFactor)) : ceiling;
}
