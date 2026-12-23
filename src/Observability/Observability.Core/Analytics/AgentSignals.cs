using Observability.Core.Model;

namespace Observability.Core.Analytics;

/// <summary>
/// Golden signals and AI signals for one agent over a window (OB-F06). Rates are 0 when there was nothing to measure.
/// </summary>
/// <param name="WindowHours">Window length in hours.</param>
/// <param name="Traces">Traces.</param>
/// <param name="LatencyP50Ms">Median trace duration.</param>
/// <param name="LatencyP95Ms">95th percentile.</param>
/// <param name="LatencyP99Ms">99th percentile.</param>
/// <param name="ErrorRate">Share of traces with an error.</param>
/// <param name="ThroughputPerHour">Traces per hour.</param>
/// <param name="Saturation">Share of spans refused by a rate limit.</param>
/// <param name="Tokens">Input and output tokens.</param>
/// <param name="Cost">Model cost.</param>
/// <param name="GuardrailBlockRate">Share of inspected calls blocked.</param>
/// <param name="ToolFailureRate">Share of tool calls denied or failed.</param>
/// <param name="FallbackRate">Share of model calls served by a fallback.</param>
/// <param name="CacheHitRate">Share of model calls served partly from cache.</param>
/// <param name="HandoffRate">Share of traces handed to a person.</param>
public sealed record AgentSignals(
    double WindowHours,
    long Traces,
    double? LatencyP50Ms,
    double? LatencyP95Ms,
    double? LatencyP99Ms,
    double ErrorRate,
    double ThroughputPerHour,
    double Saturation,
    long Tokens,
    decimal Cost,
    double GuardrailBlockRate,
    double ToolFailureRate,
    double FallbackRate,
    double CacheHitRate,
    double HandoffRate)
{
    /// <summary>
    /// Computes the signals from raw counts.
    /// </summary>
    /// <param name="counts">Counts.</param>
    /// <param name="window">Window length.</param>
    /// <returns>Signals.</returns>
    public static AgentSignals From(SignalCounts counts, TimeSpan window) => new(
        window.TotalHours,
        counts.Traces,
        counts.P50Ms,
        counts.P95Ms,
        counts.P99Ms,
        Rate(counts.ErrorTraces, counts.Traces),
        window.TotalHours > 0 ? counts.Traces / window.TotalHours : 0,
        Rate(counts.RateLimited, counts.Spans),
        counts.InputTokens + counts.OutputTokens,
        counts.Cost,
        Rate(counts.GuardrailBlocks, counts.Inspected),
        Rate(counts.ToolFailures, counts.ToolCalls),
        Rate(counts.Fallbacks, counts.LlmCalls),
        Rate(counts.CacheHits, counts.LlmCalls),
        Rate(counts.HandoffTraces, counts.Traces));

    /// <summary>
    /// A share, 0 when the denominator is 0.
    /// </summary>
    /// <param name="part">Part.</param>
    /// <param name="whole">Whole.</param>
    /// <returns>The share.</returns>
    public static double Rate(long part, long whole) => whole == 0 ? 0 : (double)part / whole;
}
