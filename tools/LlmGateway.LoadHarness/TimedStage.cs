using System.Collections.Concurrent;
using System.Diagnostics;
using LlmGateway.Pipeline;

namespace LlmGateway.LoadHarness;

/// <summary>
/// Wraps a pipeline stage and records the time spent in it, excluding the stages after it, so a load run shows where
/// the gateway's own time goes (<c>/harness/stages</c>).
/// </summary>
/// <param name="inner">The stage.</param>
/// <param name="timings">Ticks and calls per stage.</param>
public sealed class TimedStage(ILlmStage inner, ConcurrentDictionary<string, (long Ticks, long Calls)> timings) : ILlmStage
{
    /// <inheritdoc />
    public int Order => inner.Order;

    /// <inheritdoc />
    public async Task InvokeAsync(LlmContext context, LlmDelegate next)
    {
        long nested = 0;
        var started = Stopwatch.GetTimestamp();
        try
        {
            await inner.InvokeAsync(context, async c =>
            {
                var entered = Stopwatch.GetTimestamp();
                try
                {
                    await next(c);
                }
                finally
                {
                    nested += Stopwatch.GetTimestamp() - entered;
                }
            });
        }
        finally
        {
            var own = Stopwatch.GetTimestamp() - started - nested;
            timings.AddOrUpdate(inner.GetType().Name, (own, 1), (_, t) => (t.Ticks + own, t.Calls + 1));
        }
    }

    /// <summary>
    /// Mean milliseconds per call for each stage.
    /// </summary>
    /// <param name="timings">Recorded timings.</param>
    /// <returns>Stage name to mean milliseconds.</returns>
    public static IReadOnlyDictionary<string, double> Means(ConcurrentDictionary<string, (long Ticks, long Calls)> timings) =>
        timings.ToDictionary(t => t.Key, t => Math.Round(t.Value.Ticks * 1000.0 / Stopwatch.Frequency / Math.Max(1, t.Value.Calls), 3));
}
