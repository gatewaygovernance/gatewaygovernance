using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Agent.Sdk.Handoff;

/// <summary>
/// Runs the fallback of handoffs nobody acknowledged within their SLA (AR-F14). Every replica sweeps; the fallback is
/// idempotent, so overlapping sweeps are harmless.
/// </summary>
/// <param name="handoffs">Handoff service.</param>
/// <param name="options">Handoff routing (interval).</param>
/// <param name="clock">Time source.</param>
/// <param name="logger">Logger.</param>
public sealed class HandoffSweeper(HandoffService handoffs, IOptions<HandoffOptions> options, TimeProvider clock, ILogger<HandoffSweeper> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.SweepInterval, clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var fellBack = await handoffs.SweepAsync();
                if (fellBack > 0) logger.LogWarning("{Count} handoffs passed their acknowledgement SLA; their fallback ran.", fellBack);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "The handoff sweep failed; it runs again at the next interval.");
            }
        }
    }
}
