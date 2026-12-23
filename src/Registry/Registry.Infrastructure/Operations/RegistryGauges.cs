using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Registry.Domain.Agents;
using Registry.Domain.BreakGlass;
using Registry.Domain.Lifecycle;
using Registry.Domain.Vendors;
using Registry.Infrastructure.Persistence;

namespace Registry.Infrastructure.Operations;

/// <summary>
/// Operational gauges for dashboards and alerts (plan items 6.6–6.7), refreshed every few minutes from the database:
/// vendor agreements and attestations expiring soon, active break-glass grants, undispatched outbox messages
/// (change-propagation lag), the registry trail export lag, and the lifecycle backlog (LC-04): pending credential
/// revocations, and active agents past expiry or recertification, which only grow when the lifecycle sweep is failing.
/// </summary>
/// <param name="scopes">Scope factory.</param>
/// <param name="clock">Time source.</param>
/// <param name="logger">Logger.</param>
public sealed class RegistryGauges(IServiceScopeFactory scopes, TimeProvider clock, ILogger<RegistryGauges> logger) : BackgroundService
{
    /// <summary>Meter name.</summary>
    public const string MeterName = "McpRegistry";

    /// <summary>Look-ahead for "expiring soon".</summary>
    private static readonly TimeSpan ExpiryWindow = TimeSpan.FromDays(30);

    private readonly Meter _meter = new(MeterName);
    private Snapshot _current = new(0, 0, 0, 0, 0, 0, 0, -1);

    /// <summary>The latest values.</summary>
    public Snapshot Current => Volatile.Read(ref _current);

    /// <summary>
    /// Reads all gauges once.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The values.</returns>
    public async Task<Snapshot> RefreshAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RegistryDbContext>();
        var now = clock.GetUtcNow();
        var horizonDay = DateOnly.FromDateTime((now + ExpiryWindow).UtcDateTime);
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        var agreements = await db.Vendors.AsNoTracking()
            .SelectMany(v => v.Agreements)
            .CountAsync(a => a.Status == AgreementStatus.Active && a.ExpiryDate != null && a.ExpiryDate >= today && a.ExpiryDate <= horizonDay, cancellationToken);
        var attestations = await db.Attestations.AsNoTracking().CountAsync(a => a.ExpiresAt > now && a.ExpiresAt <= now + ExpiryWindow, cancellationToken);
        var breakGlass = await db.BreakGlassGrants.AsNoTracking().CountAsync(g => g.Status == BreakGlassStatus.Active && g.ExpiresAt > now, cancellationToken);
        var outbox = await db.OutboxMessages.AsNoTracking().CountAsync(m => m.DispatchedAt == null, cancellationToken);
        var lastSequence = await db.AuditEvents.AsNoTracking().MaxAsync(e => (long?)e.Sequence, cancellationToken) ?? 0;
        var exported = await db.AuditExportWatermarks.AsNoTracking().Select(w => (long?)w.LastSequence).SingleOrDefaultAsync(cancellationToken) ?? 0;

        var revocations = await db.CredentialRevocations.AsNoTracking().CountAsync(r => r.Status == CredentialRevocationStatus.Pending, cancellationToken);
        var lapsed = await db.Agents.AsNoTracking().CountAsync(a => a.LifecycleState == LifecycleState.Active && (a.ExpiresAt <= now || a.RecertificationDueAt <= now), cancellationToken);

        var lastReconciliation = await db.ReconciliationRuns.AsNoTracking().MaxAsync(r => (DateTimeOffset?)r.RunAt, cancellationToken);
        var reconciliationAge = lastReconciliation is { } ran ? (long)(now - ran).TotalSeconds : -1;

        var snapshot = new Snapshot(agreements, attestations, breakGlass, outbox, lastSequence - exported, revocations, lapsed, reconciliationAge);
        Volatile.Write(ref _current, snapshot);
        return snapshot;
    }

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _meter.CreateObservableGauge("registry.agreements.expiring", () => Current.AgreementsExpiring, description: "Active vendor agreements expiring within 30 days.");
        _meter.CreateObservableGauge("registry.attestations.expiring", () => Current.AttestationsExpiring, description: "Attestations expiring within 30 days.");
        _meter.CreateObservableGauge("registry.break_glass.active", () => Current.BreakGlassActive, description: "Break-glass grants in force.");
        _meter.CreateObservableGauge("registry.outbox.pending", () => Current.OutboxPending, description: "Change events not yet published.");
        _meter.CreateObservableGauge("registry.audit_export.lag", () => Current.AuditExportLag, description: "Trail entries not yet exported to the audit pipeline.");
        _meter.CreateObservableGauge("registry.lifecycle.revocations_pending", () => Current.RevocationsPending, description: "Credential revocations waiting for their owner's confirmation.");
        _meter.CreateObservableGauge("registry.lifecycle.lapsed_active", () => Current.LapsedActive, description: "Active agents past expiry or recertification; above zero means the lifecycle sweep is not running.");
        _meter.CreateObservableGauge("registry.reconciliation.age", () => Current.ReconciliationAgeSeconds, "s", "Seconds since the last reconciliation run (-1 when none has run), for the source-inactivity alert (AU-I01).");
        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            try
            {
                await RefreshAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Refreshing registry gauges failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        _meter.Dispose();
        base.Dispose();
    }

    /// <summary>
    /// Gauge values.
    /// </summary>
    /// <param name="AgreementsExpiring">Agreements expiring within 30 days.</param>
    /// <param name="AttestationsExpiring">Attestations expiring within 30 days.</param>
    /// <param name="BreakGlassActive">Active break-glass grants.</param>
    /// <param name="OutboxPending">Undispatched outbox messages.</param>
    /// <param name="AuditExportLag">Trail entries not yet exported.</param>
    /// <param name="RevocationsPending">Credential revocations awaiting confirmation.</param>
    /// <param name="LapsedActive">Active agents past expiry or recertification.</param>
    /// <param name="ReconciliationAgeSeconds">Seconds since the last reconciliation run, or -1.</param>
    public sealed record Snapshot(
        int AgreementsExpiring, int AttestationsExpiring, int BreakGlassActive, int OutboxPending, long AuditExportLag, int RevocationsPending = 0, int LapsedActive = 0,
        long ReconciliationAgeSeconds = -1);
}
