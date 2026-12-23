using Platform.Controls.Catalog;
using System.Diagnostics.Metrics;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Messaging;
using Registry.Domain.Agents;
using Registry.Domain.Common;
using Registry.Infrastructure.Operations;
using Registry.Infrastructure.Persistence;

namespace Registry.Infrastructure.Reconciliation;

/// <summary>
/// One reconciliation run, recorded in the chained audit trail (append-only by trigger).
/// </summary>
public sealed class ReconciliationRun : IAuditable
{
    /// <summary>
    /// For EF Core.
    /// </summary>
    private ReconciliationRun()
    {
    }

    /// <summary>Id.</summary>
    public Guid Id { get; private set; }

    /// <summary>When the run happened.</summary>
    public DateTimeOffset RunAt { get; private set; }

    /// <summary>Sources read (directory, gateways).</summary>
    public string Sources { get; private set; } = string.Empty;

    /// <summary>Number of drifts.</summary>
    public int DriftCount { get; private set; }

    /// <summary>Drifts (JSON array).</summary>
    public string Drifts { get; private set; } = "[]";

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Records a run.
    /// </summary>
    /// <param name="runAt">Run time.</param>
    /// <param name="sources">Sources read.</param>
    /// <param name="drifts">Drifts found.</param>
    /// <returns>The run.</returns>
    public static ReconciliationRun Create(DateTimeOffset runAt, IEnumerable<string> sources, IReadOnlyList<Drift> drifts) => new()
    {
        Id = Guid.NewGuid(),
        RunAt = runAt,
        Sources = string.Join(',', sources),
        DriftCount = drifts.Count,
        Drifts = JsonSerializer.Serialize(drifts, JsonSerializerOptions.Web),
    };

    /// <summary>
    /// The drifts.
    /// </summary>
    /// <returns>Drifts.</returns>
    public IReadOnlyList<Drift> ReadDrifts() => JsonSerializer.Deserialize<List<Drift>>(Drifts, JsonSerializerOptions.Web) ?? [];

    /// <inheritdoc />
    public object ToAuditSnapshot() => new { RunAt, Sources, DriftCount };
}

/// <summary>
/// Control ids applied by reconciliation.
/// </summary>
public static class ReconciliationControls
{
    /// <summary>directory-reconciliation: an identity whose directory principal contradicts the registry is suspended (HI-03).</summary>
    public const string BoundaryEnforcement = ControlKeys.DirectoryReconciliation;

    /// <summary>Drift action when the identity was suspended.</summary>
    public const string Suspended = "identity-suspended";
}

/// <summary>
/// Scheduled reconciliation (plan item 6.10, RG-I03, directory-reconciliation, HI-03): reads the registry, Entra ID (Microsoft Graph) and
/// every gateway's enforcement state through APIs, records the result in the chained trail and publishes
/// <c>reconciliation-drift</c> (alerting and ticketing subscribe) whenever drift is found. An identity whose directory
/// principal contradicts the registry (<c>boundary-mismatch</c>) is suspended, in the mode directory-reconciliation sets for the agent. A
/// directory event (<see cref="Trigger"/>) runs reconciliation early, so out-of-band changes are found within
/// <see cref="ReconciliationOptions.DirectoryEventDelay"/> rather than at the next interval.
/// </summary>
/// <param name="scopes">Scope factory.</param>
/// <param name="options">Reconciliation options.</param>
/// <param name="clock">Time source.</param>
/// <param name="logger">Logger.</param>
public sealed class ReconciliationService(
    IServiceScopeFactory scopes,
    IOptions<ReconciliationOptions> options,
    TimeProvider clock,
    ILogger<ReconciliationService> logger) : BackgroundService
{
    /// <summary>Directory events received, for the directory-source inactivity alert (AU-I01).</summary>
    private static readonly Counter<long> DirectoryEvents = new Meter(RegistryGauges.MeterName).CreateCounter<long>("registry.directory_events.received");

    private readonly Channel<bool> _triggers = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>
    /// Asks for an early run after directory events; several requests before it starts cause one run.
    /// </summary>
    /// <param name="events">Number of directory events received.</param>
    /// <returns><c>false</c> when scheduled reconciliation is disabled, so nothing will run.</returns>
    public bool Trigger(int events = 1)
    {
        DirectoryEvents.Add(events);
        if (!options.Value.Enabled) return false;
        _triggers.Writer.TryWrite(true);
        return true;
    }

    /// <summary>
    /// Runs one reconciliation now.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The recorded run.</returns>
    public async Task<ReconciliationRun> RunAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<RegistryDbContext>();
        var now = clock.GetUtcNow();

        var agents = (await db.Agents.AsNoTracking().ToListAsync(cancellationToken))
            .Select(a => new AgentSnapshot(
                a.Id,
                a.ExternalKey,
                a.LifecycleState,
                a.Environments.Select(e => e.IdentityPrincipalId).ToList(),
                settings.CheckTags || settings.CheckResources ? a.Environments.Select(e => Snapshot(a, e, settings.TagPrefix)).ToList() : null))
            .ToList();
        var mirror = (await db.EnforcementRecords.AsNoTracking().ToListAsync(cancellationToken))
            .GroupBy(r => r.AgentId)
            .Select(g => g.OrderBy(r => r.SetAt).Last())
            .Select(r => new EnforcementEntry(Reconciler.Mirror, r.AgentId, r.Level, r.ExpiresAt));
        var sources = new List<string>();

        IReadOnlyList<DirectoryPrincipal>? directory = null;
        if (settings.CheckDirectory)
        {
            directory = await services.GetRequiredService<IDirectoryPrincipalSource>().ListAgentPrincipalsAsync(cancellationToken);
            sources.Add("directory");
        }

        IReadOnlyList<ResourceIdentity>? resources = null;
        if (settings.CheckResources)
        {
            resources = await services.GetRequiredService<IResourceIdentitySource>().ListAgentIdentitiesAsync(cancellationToken);
            sources.Add("resources");
        }

        var enforcement = new List<EnforcementEntry>(mirror);
        var gatewaySource = services.GetRequiredService<IGatewayStateSource>();
        foreach (var gateway in settings.Gateways)
        {
            enforcement.AddRange(await gatewaySource.ListAsync(gateway, cancellationToken));
            sources.Add(gateway.Name);
        }

        var compared = Reconciler.Compare(
            agents, directory, enforcement, settings.Gateways.Select(g => g.Name).ToList(), now, resources, new ResourceRules(settings.TagPrefix, settings.BoundaryResourceGroupPrefix));
        var drifts = await SuspendConflictingAsync(db, services.GetService<IControls>(), compared, now, cancellationToken);
        var run = ReconciliationRun.Create(now, sources, drifts);
        db.ReconciliationRuns.Add(run);
        await db.SaveChangesAsync(cancellationToken);

        if (drifts.Count > 0)
        {
            logger.LogWarning("Reconciliation found {Count} drift(s).", drifts.Count);
            await services.GetRequiredService<IIntegrationEventTransport>().PublishAsync(
                new IntegrationEvent(Guid.NewGuid(), IntegrationTopics.ReconciliationDrift, "ReconciliationDrift", now, JsonSerializer.Serialize(new { runId = run.Id, drifts }, JsonSerializerOptions.Web)),
                cancellationToken);
        }

        return run;
    }

    /// <summary>
    /// The tags an identity's directory principal must carry: governance tags, then the identity's boundary tags.
    /// </summary>
    private static IdentitySnapshot Snapshot(Agent agent, AgentIdentity identity, string prefix)
    {
        var environment = identity.EnvironmentType.ToString().ToLowerInvariant();
        return new IdentitySnapshot(
            environment,
            identity.IdentityPrincipalId,
            [
                $"{prefix}registry-id:{agent.Id}",
                $"{prefix}environment:{environment}",
                $"{prefix}class:{agent.Class.ToString().ToLowerInvariant()}",
                $"{prefix}sponsor:{identity.SponsorOverrideId ?? agent.SponsorId}",
                .. identity.BoundaryTags,
            ],
            identity.State == IdentityState.Active);
    }

    /// <summary>
    /// Suspends each identity whose principal contradicts the registry, in the mode directory-reconciliation sets for its agent, and
    /// records what was done on the drift.
    /// </summary>
    private async Task<IReadOnlyList<Drift>> SuspendConflictingAsync(RegistryDbContext db, IControls? controls, IReadOnlyList<Drift> drifts, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var result = new List<Drift>();
        foreach (var drift in drifts)
        {
            if (drift.Kind != "boundary-mismatch" || drift.AgentId is not { } agentId || drift.Environment is not { } environment)
            {
                result.Add(drift);
                continue;
            }

            var mode = controls?.ModeFor(ReconciliationControls.BoundaryEnforcement, ControlTarget.Agent(drift.Subject)) ?? ControlMode.Enforce;
            var agent = mode == ControlMode.Off ? null : await db.Agents.FindAsync([agentId], cancellationToken);
            var type = Enum.Parse<EnvironmentType>(environment, ignoreCase: true);
            if (agent?.IdentityIn(type) is not { State: IdentityState.Active }
                || agent.LifecycleState is LifecycleState.Retiring or LifecycleState.Retired)
            {
                result.Add(drift);
                continue;
            }

            if (mode == ControlMode.Audit)
            {
                result.Add(drift with { Action = $"audit:{ReconciliationControls.Suspended}" });
                continue;
            }

            agent.SetIdentityState(type, IdentityState.Suspended, $"reconciliation: {drift.Detail}", now);
            logger.LogWarning("Reconciliation suspended the {Environment} identity of {ExternalKey}: its directory principal contradicts the registry.", environment, drift.Subject);
            result.Add(drift with { Action = ReconciliationControls.Suspended });
        }

        return result;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;

        do
        {
            try
            {
                await RunAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Reconciliation failed; it runs again at the next interval.");
            }
        }
        while (await WaitForNextRunAsync(stoppingToken));
    }

    /// <summary>
    /// Waits for the interval, or for a directory event plus <see cref="ReconciliationOptions.DirectoryEventDelay"/>.
    /// </summary>
    /// <returns><c>false</c> when the service is stopping.</returns>
    private async Task<bool> WaitForNextRunAsync(CancellationToken stoppingToken)
    {
        using var interval = new CancellationTokenSource(options.Value.Interval, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, interval.Token);
        try
        {
            await _triggers.Reader.ReadAsync(linked.Token);
            await Task.Delay(options.Value.DirectoryEventDelay, clock, stoppingToken);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
        }

        return !stoppingToken.IsCancellationRequested;
    }

}
