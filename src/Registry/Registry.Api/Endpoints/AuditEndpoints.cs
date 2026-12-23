using Microsoft.EntityFrameworkCore;
using Registry.Api.Security;
using Registry.Contracts.Audit;
using Registry.Domain.Common;
using Registry.Infrastructure.Auditing;
using Registry.Infrastructure.AuditPipeline;
using Registry.Infrastructure.Reconciliation;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Endpoints;

/// <summary>
/// Read access to the immutable registry audit trail and its hash-chain verification (<c>/v1/audit</c>, registry-audit-trail).
/// Admin only.
/// </summary>
public static class AuditEndpoints
{
    /// <summary>Largest page of audit events returned by one request.</summary>
    private const int MaxTake = 500;

    /// <summary>Most directory events accepted in one request.</summary>
    private const int MaxDirectoryEvents = 500;

    /// <summary>
    /// Maps the audit endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapAuditEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/audit").WithTags("Audit").RequireAuthorization(RegistryPolicies.Administer);
        group.MapGet("/", ListAsync);
        group.MapGet("/verify", VerifyAsync);

        v1.MapGet("/audit/invocations", QueryInvocationsAsync).WithTags("Audit").RequireAuthorization(RegistryPolicies.AuditRead);

        var reconciliation = v1.MapGroup("/reconciliation").WithTags("Reconciliation");
        reconciliation.MapGet("/latest", LatestReconciliationAsync).RequireAuthorization(RegistryPolicies.AuditRead);
        reconciliation.MapPost("/runs", async (ReconciliationService service, CancellationToken ct) => TypedResults.Ok(Report(await service.RunAsync(ct))))
            .RequireAuthorization(RegistryPolicies.Administer);
        reconciliation.MapPost("/directory-events", ReceiveDirectoryEvents).RequireAuthorization(RegistryPolicies.DirectoryEvents);
    }

    /// <summary>
    /// Accepts directory audit events and runs reconciliation early (HI-03), so a principal created or changed outside
    /// governance is found within minutes. 409 while scheduled reconciliation is disabled.
    /// </summary>
    /// <param name="request">Events.</param>
    /// <param name="service">Reconciliation.</param>
    /// <param name="logger">Logger.</param>
    /// <returns>202, or 409.</returns>
    private static IResult ReceiveDirectoryEvents(DirectoryEventsRequest request, ReconciliationService service, ILogger<ReconciliationService> logger)
    {
        if (request.Events is not { Count: >= 1 and <= MaxDirectoryEvents } events) throw new DomainRuleException("validation.events", $"Send 1-{MaxDirectoryEvents} events.");
        foreach (var directoryEvent in events)
        {
            Guard.NotBlank(directoryEvent.Type, "type");
            Guard.NotBlank(directoryEvent.PrincipalId, "principalId");
        }

        if (!service.Trigger(events.Count))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Scheduled reconciliation is disabled (Reconciliation:Enabled).");
        }

        logger.LogInformation("Directory reported {Count} event(s); reconciliation runs early.", events.Count);
        return TypedResults.Accepted((string?)null);
    }

    /// <summary>
    /// Returns the latest reconciliation run (RG-I03), or 404 before the first run.
    /// </summary>
    /// <param name="db">Registry database context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The report.</returns>
    private static async Task<IResult> LatestReconciliationAsync(RegistryDbContext db, CancellationToken cancellationToken) =>
        await db.ReconciliationRuns.AsNoTracking().OrderByDescending(r => r.RunAt).FirstOrDefaultAsync(cancellationToken) is { } run
            ? TypedResults.Ok(Report(run))
            : TypedResults.NotFound();

    /// <summary>
    /// Shapes a run for the API.
    /// </summary>
    private static ReconciliationReport Report(ReconciliationRun run) => new(run.Id, run.RunAt, run.Sources.Split(',', StringSplitOptions.RemoveEmptyEntries), run.ReadDrifts());

    /// <summary>
    /// Queries gateway invocation audit events (call-audit: by agent, tool, subject, time range and decision), newest first.
    /// The query itself is recorded in the registry's chained audit trail before it runs.
    /// </summary>
    /// <param name="db">Registry database context.</param>
    /// <param name="store">Invocation audit store.</param>
    /// <param name="actor">Current actor.</param>
    /// <param name="clock">Time source.</param>
    /// <param name="agentId">Agent filter.</param>
    /// <param name="tool">Tool filter.</param>
    /// <param name="subjectId">Subject filter.</param>
    /// <param name="decision">Decision filter.</param>
    /// <param name="from">Start (default 24 hours ago).</param>
    /// <param name="to">End (default now).</param>
    /// <param name="limit">Page size (1-500, default 100).</param>
    /// <param name="continuation">Continuation from the previous page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A page of events.</returns>
    private static async Task<IResult> QueryInvocationsAsync(
        RegistryDbContext db,
        IInvocationAuditStore store,
        IAuditActor actor,
        TimeProvider clock,
        Guid? agentId,
        string? tool,
        string? subjectId,
        string? decision,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int? limit,
        string? continuation,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var query = new InvocationAuditQuery(agentId, tool, subjectId, decision, from ?? now.AddDays(-1), to ?? now, Math.Clamp(limit ?? 100, 1, MaxTake), continuation);
        db.AuditQueries.Add(AuditQueryRecord.Create(actor.ActorId, now, query));
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(await store.QueryAsync(query, cancellationToken));
    }

    /// <summary>
    /// Lists audit events, newest first, optionally for one entity.
    /// </summary>
    private static async Task<IResult> ListAsync(
        RegistryDbContext db,
        string? entityType,
        string? entityId,
        int? take,
        CancellationToken cancellationToken)
    {
        var query = db.AuditEvents.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(entityType)) query = query.Where(e => e.EntityType == entityType);
        if (!string.IsNullOrWhiteSpace(entityId)) query = query.Where(e => e.EntityId == entityId);

        var events = await query
            .OrderByDescending(e => e.Sequence)
            .Take(Math.Clamp(take ?? 100, 1, MaxTake))
            .Select(e => new AuditEventDto(e.Sequence, e.OccurredAt, e.ActorId, e.Action, e.EntityType, e.EntityId, e.Before, e.After, e.Hash))
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(events);
    }

    /// <summary>
    /// Recomputes the hash chain and reports whether it is intact.
    /// </summary>
    private static async Task<IResult> VerifyAsync(AuditChainVerifier verifier, CancellationToken cancellationToken)
    {
        var result = await verifier.VerifyAsync(cancellationToken);
        return TypedResults.Ok(new AuditVerificationResult(result.Intact, result.EventsVerified, result.FirstBrokenSequence));
    }
}
