using Microsoft.Extensions.Options;
using Observability.Core.Online;
using Observability.Core.Storage;

namespace Observability.Api.Workers;

/// <summary>
/// How often each background job runs (<c>Observability:Jobs</c>).
/// </summary>
public sealed class JobOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Observability:Jobs";

    /// <summary>Drift and budget checks.</summary>
    public TimeSpan Monitor { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Retention purge.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromHours(24);

    /// <summary>Online evaluation.</summary>
    public TimeSpan OnlineEvaluation { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Whether the jobs run in this process; tests turn them off and run them directly.</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// Runs a job on an interval. A failed run is logged and the next one still happens.
/// </summary>
/// <param name="name">Job name.</param>
/// <param name="interval">Interval.</param>
/// <param name="enabled">Whether to run.</param>
/// <param name="logger">Logger.</param>
public abstract class PeriodicWorker(string name, TimeSpan interval, bool enabled, ILogger logger) : BackgroundService
{
    /// <summary>
    /// One run.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    protected abstract Task RunOnceAsync(CancellationToken cancellationToken);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!enabled) return;
        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "The {Job} job failed; it runs again in {Interval}.", name, interval);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

/// <summary>
/// Runs the drift and budget monitor.
/// </summary>
/// <param name="monitor">Monitor.</param>
/// <param name="jobs">Job settings.</param>
/// <param name="logger">Logger.</param>
public sealed class MonitorWorker(AgentMonitor monitor, IOptions<JobOptions> jobs, ILogger<MonitorWorker> logger)
    : PeriodicWorker("monitor", jobs.Value.Monitor, jobs.Value.Enabled, logger)
{
    /// <inheritdoc />
    protected override Task RunOnceAsync(CancellationToken cancellationToken) => monitor.RunAsync(cancellationToken);
}

/// <summary>
/// Runs the retention purge (OB-O04).
/// </summary>
/// <param name="store">Store.</param>
/// <param name="clock">Time source.</param>
/// <param name="jobs">Job settings.</param>
/// <param name="logger">Logger.</param>
public sealed class RetentionWorker(IObservabilityStore store, TimeProvider clock, IOptions<JobOptions> jobs, ILogger<RetentionWorker> logger)
    : PeriodicWorker("retention", jobs.Value.Retention, jobs.Value.Enabled, logger)
{
    /// <inheritdoc />
    protected override async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var purged = await store.PurgeAsync(clock.GetUtcNow(), cancellationToken);
        logger.LogInformation("Retention purge removed {Spans} spans and {Traces} traces, and cleared content on {Content} spans.", purged.Spans, purged.Traces, purged.ContentCleared);
    }
}

/// <summary>
/// Runs online evaluation (EV-F07) over the last day's captured traces.
/// </summary>
/// <param name="evaluator">Evaluator.</param>
/// <param name="options">Online evaluation settings.</param>
/// <param name="clock">Time source.</param>
/// <param name="jobs">Job settings.</param>
/// <param name="logger">Logger.</param>
public sealed class OnlineEvaluationWorker(OnlineEvaluator evaluator, IOptions<OnlineEvaluationOptions> options, TimeProvider clock, IOptions<JobOptions> jobs, ILogger<OnlineEvaluationWorker> logger)
    : PeriodicWorker("online-evaluation", jobs.Value.OnlineEvaluation, jobs.Value.Enabled && options.Value.Enabled, logger)
{
    /// <inheritdoc />
    protected override Task RunOnceAsync(CancellationToken cancellationToken) => evaluator.RunAsync(options.Value, clock.GetUtcNow().AddDays(-1), cancellationToken);
}
