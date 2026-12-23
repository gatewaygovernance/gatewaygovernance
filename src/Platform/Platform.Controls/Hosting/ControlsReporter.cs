using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Controls.Model;
using Platform.Controls.Reporting;

namespace Platform.Controls.Hosting;

/// <summary>
/// Loads the controls when the component starts (an invalid file stops it), confirms exceptions with the approval
/// source when there is one, then logs and publishes the effective-controls report at startup, whenever an exception
/// ends, and whenever re-confirmation changes which exceptions apply (ADR-0011 decisions 6–8).
/// </summary>
/// <param name="controls">The component's controls (resolving them validates the file).</param>
/// <param name="verifiers">Exception approval sources.</param>
/// <param name="publishers">Report publishers.</param>
/// <param name="warningSources">The component's own governance warnings, added to the report.</param>
/// <param name="options">Controls options (re-check interval).</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class ControlsReporter(
    ControlSet controls,
    IEnumerable<IControlExceptionVerifier> verifiers,
    IEnumerable<IControlsReportPublisher> publishers,
    IEnumerable<IControlsWarningSource> warningSources,
    IOptions<ControlsOptions> options,
    TimeProvider clock,
    ILogger<ControlsReporter> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan VerifyTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Confirms exceptions and publishes the startup report, then starts watching for expiries and revocations.
    /// </summary>
    /// <param name="cancellationToken">Startup cancellation.</param>
    /// <returns>A task that completes when the report is published.</returns>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await ConfirmAsync(cancellationToken);
        await PublishAsync(ControlsReportReasons.Startup, cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    /// <summary>
    /// Republishes the report as exceptions end, and re-confirms exceptions on the re-check interval.
    /// </summary>
    /// <param name="stoppingToken">Stops the watch.</param>
    /// <returns>A task that completes when stopped or nothing is pending.</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var recheck = controls.RequiresConfirmation && controls.ExceptionClaims().Count > 0 ? options.Value.ExceptionRecheckInterval : (TimeSpan?)null;
        var nextRecheck = clock.GetUtcNow() + recheck;
        try
        {
            while (Earliest(controls.NextChangeAfter(clock.GetUtcNow()), nextRecheck) is { } next)
            {
                var wait = next - clock.GetUtcNow();
                if (wait > TimeSpan.Zero) await Task.Delay(Clamp(wait), clock, stoppingToken);
                var now = clock.GetUtcNow();
                if (now < next) continue;

                if (nextRecheck <= now)
                {
                    nextRecheck = now + recheck;
                    if (await ConfirmAsync(stoppingToken)) await PublishAsync(ControlsReportReasons.ExceptionsRechecked, stoppingToken);
                }
                else
                {
                    await PublishAsync(ControlsReportReasons.ExceptionExpired, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// Asks the approval sources to confirm the file's exceptions. A failing or slow source confirms nothing, so the
    /// affected controls run at their stricter mode.
    /// </summary>
    /// <returns><c>true</c> when the set of confirmed exceptions changed.</returns>
    private async Task<bool> ConfirmAsync(CancellationToken cancellationToken)
    {
        if (!controls.RequiresConfirmation) return false;
        var claims = controls.ExceptionClaims();
        var before = controls.Report().Controls.SelectMany(Exceptions).ToList();
        var confirmed = new HashSet<ExceptionClaim>();
        if (claims.Count > 0)
        {
            foreach (var verifier in verifiers.Where(v => v.IsEnabled))
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(VerifyTimeout);
                    confirmed.UnionWith(await verifier.ConfirmAsync(claims, timeout.Token));
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Confirming control exceptions with {Verifier} failed; unconfirmed exceptions do not apply.", verifier.GetType().Name);
                }
            }
        }

        controls.Confirm(confirmed);
        foreach (var claim in claims.Where(c => !confirmed.Contains(c)))
        {
            logger.LogWarning("Control exception {ExceptionId} for {Control} {Target} is not confirmed as approved; the control runs at its stricter mode.", claim.ExceptionId, claim.ControlId, claim.Target?.ToString() ?? "(component)");
        }

        return !before.SequenceEqual(controls.Report().Controls.SelectMany(Exceptions));
    }

    /// <summary>
    /// Logs the report and its warnings, then hands it to every publisher. A failing publisher is logged, not fatal.
    /// </summary>
    private async Task PublishAsync(string reason, CancellationToken cancellationToken)
    {
        var report = controls.Report();
        report = report with { Warnings = [.. report.Warnings, .. warningSources.SelectMany(s => s.Warnings(report.GeneratedAt))] };
        foreach (var warning in report.Warnings) logger.LogWarning("Controls: {Warning}", warning);
        logger.LogInformation("Effective controls ({Reason}): {Report}", reason, JsonSerializer.Serialize(report, Json));

        foreach (var publisher in publishers)
        {
            try
            {
                await publisher.PublishAsync(report, reason, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Publishing the effective-controls report with {Publisher} failed.", publisher.GetType().Name);
            }
        }
    }

    /// <summary>
    /// A control's exceptions as reported, for detecting confirmation changes.
    /// </summary>
    private static IEnumerable<ControlExceptionReport?> Exceptions(ControlReport control) =>
        control.Overrides.Select(o => o.Exception).Prepend(control.Exception);

    /// <summary>
    /// Returns the earlier of two optional times.
    /// </summary>
    private static DateTimeOffset? Earliest(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b : b is null ? a : a < b ? a : b;

    /// <summary>
    /// Keeps a delay within what timers accept; a longer wait simply re-checks.
    /// </summary>
    private static TimeSpan Clamp(TimeSpan wait) => wait > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : wait;
}
