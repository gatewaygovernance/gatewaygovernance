using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Platform.Controls.Hosting;
using Platform.Controls.Model;
using Registry.Api.Controls;
using Registry.Api.Errors;
using Registry.Api.Mapping;
using Registry.Api.Security;
using Registry.Contracts.Controls;
using Registry.Infrastructure.Persistence;
using DomainControlException = Registry.Domain.Controls.ControlException;

namespace Registry.Api.Endpoints;

/// <summary>
/// Control exceptions (<c>/v1/control-exceptions</c>, ADR-0011 decision 6): requested by an editor, decided by an
/// approver other than the requester, revocable; and confirmation of controls-file claims for the pipeline
/// (<c>/v1/control-exceptions/confirm</c>) and gateways (<c>/v1/gateway/control-exceptions/confirm</c>).
/// </summary>
public static class ControlExceptionEndpoints
{
    /// <summary>
    /// Maps the control exception endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapControlExceptionEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/control-exceptions").WithTags("Control exceptions");
        group.MapGet("/", ListAsync);
        group.MapGet("/{id:guid}", GetAsync);
        group.MapPost("/", RequestAsync).RequireAuthorization(RegistryPolicies.Write);
        group.MapPost("/{id:guid}/approval", (Guid id, ClaimsPrincipal user, RegistryDbContext db, TimeProvider clock, CancellationToken ct) =>
            ApplyAsync(id, db, clock, ct, (e, now) => e.Approve(user.RequiredActorId(), now))).RequireAuthorization(RegistryPolicies.Approve);
        group.MapPost("/{id:guid}/reject", (Guid id, ControlExceptionDecision decision, ClaimsPrincipal user, RegistryDbContext db, TimeProvider clock, CancellationToken ct) =>
            ApplyAsync(id, db, clock, ct, (e, now) => e.Reject(user.RequiredActorId(), decision.Reason, now))).RequireAuthorization(RegistryPolicies.Approve);
        group.MapPost("/{id:guid}/revoke", (Guid id, ControlExceptionDecision decision, ClaimsPrincipal user, RegistryDbContext db, TimeProvider clock, CancellationToken ct) =>
            ApplyAsync(id, db, clock, ct, (e, now) => e.Revoke(user.RequiredActorId(), decision.Reason, now))).RequireAuthorization(RegistryPolicies.Approve);
        group.MapPost("/confirm", ConfirmAsync);
    }

    /// <summary>
    /// Maps claim confirmation for gateways under <c>/v1/gateway</c>.
    /// </summary>
    /// <param name="gateway">The gateway group.</param>
    public static void MapGatewayExceptionConfirmation(this RouteGroupBuilder gateway) =>
        gateway.MapPost("/control-exceptions/confirm", ConfirmAsync);

    /// <summary>
    /// Lists exceptions, optionally by component, newest first.
    /// </summary>
    private static async Task<IResult> ListAsync(RegistryDbContext db, string? component, CancellationToken cancellationToken)
    {
        var query = db.ControlExceptions.AsNoTracking();
        if (component is not null) query = query.Where(e => e.Component == component);
        var records = await query.OrderByDescending(e => e.RequestedAt).Take(500).ToListAsync(cancellationToken);
        return TypedResults.Ok(records.Select(e => e.ToResponse()).ToList());
    }

    /// <summary>
    /// Returns one exception.
    /// </summary>
    private static async Task<IResult> GetAsync(Guid id, RegistryDbContext db, CancellationToken cancellationToken) =>
        await db.ControlExceptions.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, cancellationToken) is { } record
            ? TypedResults.Ok(record.ToResponse())
            : ApiProblems.NotFound("control exception", id);

    /// <summary>
    /// Requests an exception; the reference must be unused.
    /// </summary>
    private static async Task<IResult> RequestAsync(
        ControlExceptionRequest request, ClaimsPrincipal user, RegistryDbContext db, IOptions<ControlsOptions> controls, TimeProvider clock, CancellationToken cancellationToken)
    {
        var record = DomainControlException.Request(
            request.Reference, request.Component, request.ControlId, request.TargetKind, request.TargetName, request.Reason, request.ExpiresOn,
            controls.Value.MaxExceptionDays, user.RequiredActorId(), clock.GetUtcNow());
        if (await db.ControlExceptions.AnyAsync(e => e.Reference == record.Reference, cancellationToken))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: $"Control exception reference '{record.Reference}' is already used.");
        }

        db.ControlExceptions.Add(record);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/v1/control-exceptions/{record.Id}", record.ToResponse());
    }

    /// <summary>
    /// Confirms controls-file claims; the response lists the claims an approved record covers.
    /// </summary>
    private static async Task<IResult> ConfirmAsync(IReadOnlyList<ExceptionClaim> claims, RegistryDbContext db, TimeProvider clock, CancellationToken cancellationToken) =>
        TypedResults.Ok((await ControlExceptionConfirmation.ConfirmAsync(db, claims, clock.GetUtcNow(), cancellationToken)).ToList());

    /// <summary>
    /// Loads an exception, applies one decision, saves and returns it.
    /// </summary>
    private static async Task<IResult> ApplyAsync(Guid id, RegistryDbContext db, TimeProvider clock, CancellationToken cancellationToken, Action<DomainControlException, DateTimeOffset> step)
    {
        if (await db.ControlExceptions.FindAsync([id], cancellationToken) is not { } record) return ApiProblems.NotFound("control exception", id);

        step(record, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(record.ToResponse());
    }
}
