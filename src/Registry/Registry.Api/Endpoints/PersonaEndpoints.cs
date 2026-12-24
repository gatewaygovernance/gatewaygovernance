using Microsoft.EntityFrameworkCore;
using Registry.Api.Errors;
using Registry.Api.Security;
using Registry.Contracts.Personas;
using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Domain.Personas;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Endpoints;

/// <summary>
/// Personas (<c>/v1/personas</c>, ADR-0012 decision 1): read by anyone with registry access, defined and updated as
/// configuration (pipeline only while pipeline-only-config is enforced), never deleted — a persona no longer in use is set to
/// <c>reserved</c>.
/// </summary>
public static class PersonaEndpoints
{
    /// <summary>
    /// Maps the persona endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapPersonaEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/personas").WithTags("Personas");
        group.MapGet("/", ListAsync);
        group.MapGet("/{id}", GetAsync);
        group.MapPut("/{id}", PutAsync).RequireAuthorization(RegistryPolicies.ConfigWrite);
    }

    /// <summary>
    /// Lists personas, optionally only those still to be reviewed.
    /// </summary>
    private static async Task<IResult> ListAsync(RegistryDbContext db, TimeProvider clock, ComplianceContext compliance, bool? needsReview, CancellationToken cancellationToken)
    {
        var query = db.Personas.AsNoTracking();
        if (needsReview is { } flag) query = query.Where(p => p.NeedsReview == flag);
        var personas = await query.OrderBy(p => p.Id).ToListAsync(cancellationToken);
        var now = clock.GetUtcNow();
        return TypedResults.Ok(personas.Select(p => ToResponse(p, now, compliance)).ToList());
    }

    /// <summary>
    /// Returns one persona.
    /// </summary>
    private static async Task<IResult> GetAsync(string id, RegistryDbContext db, TimeProvider clock, ComplianceContext compliance, CancellationToken cancellationToken) =>
        await db.Personas.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, cancellationToken) is { } persona
            ? TypedResults.Ok(ToResponse(persona, clock.GetUtcNow(), compliance))
            : ApiProblems.NotFound("persona", id);

    /// <summary>
    /// Defines a persona or updates it (idempotent).
    /// </summary>
    private static async Task<IResult> PutAsync(
        string id, PersonaRequest request, RegistryDbContext db, ComplianceContext compliance, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (request.OwnerId is { } ownerId && !await db.Persons.AnyAsync(p => p.Id == ownerId, cancellationToken))
        {
            throw new DomainRuleException("persona.owner_unknown", $"Owner '{ownerId}' is not a registered person.");
        }

        var definition = ToDefinition(id, request);
        var now = clock.GetUtcNow();
        if (await db.Personas.FindAsync([id], cancellationToken) is { } existing)
        {
            existing.Update(definition, compliance, now);
            await db.SaveChangesAsync(cancellationToken);
            return TypedResults.Ok(ToResponse(existing, now, compliance));
        }

        var persona = Persona.Define(definition, compliance, now);
        db.Personas.Add(persona);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/v1/personas/{persona.Id}", ToResponse(persona, now, compliance));
    }

    /// <summary>
    /// Maps a request to a domain definition.
    /// </summary>
    private static PersonaDefinition ToDefinition(string id, PersonaRequest request) => new(
        id,
        request.Name,
        EnumText.Parse<PersonaAudience>(request.Audience, "audience"),
        request.IdentityProvider,
        request.Assurance is { } a ? new AssuranceLevels(a.Ial, a.Aal, a.Fal) : null,
        request.RegulatedCategories ?? [],
        request.OwnerId,
        request.ReviewBy,
        EnumText.Parse<PersonaStatus>(request.Status, "status"));

    /// <summary>
    /// Maps a persona to its response.
    /// </summary>
    private static PersonaResponse ToResponse(Persona persona, DateTimeOffset now, ComplianceContext compliance) => new(
        persona.Id,
        persona.Name,
        persona.Audience.ToString().ToLowerInvariant(),
        persona.IdentityProvider,
        persona.Assurance is { } a ? new AssuranceDto(a.Ial, a.Aal, a.Fal) : null,
        persona.RegulatedCategories,
        persona.OwnerId,
        persona.ReviewBy,
        persona.Status.ToString().ToLowerInvariant(),
        persona.NeedsReview,
        persona.IsUsableAt(now, compliance.Lifecycle.PersonaGrace),
        persona.UpdatedAt);
}
