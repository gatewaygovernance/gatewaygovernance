using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Registry.Api.Errors;
using Registry.Api.Mapping;
using Registry.Api.Security;
using Registry.Contracts.People;
using Registry.Domain.People;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Endpoints;

/// <summary>
/// CRUD endpoints for people who hold agent roles (<c>/v1/persons</c>).
/// </summary>
public static class PersonEndpoints
{
    /// <summary>Refusal detail for identity and status changes by a caller who cannot synchronise people.</summary>
    private const string PeopleSyncRequired = "Changing a person's sign-in identity or active status requires the pipeline or an identity administrator.";

    /// <summary>
    /// Maps the person endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapPersonEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/persons").WithTags("People");
        group.MapGet("/", ListAsync);
        group.MapGet("/{id:guid}", GetAsync);
        group.MapPost("/", CreateAsync).RequireAuthorization(RegistryPolicies.PeopleWrite);
        group.MapPut("/{id:guid}", UpdateAsync).RequireAuthorization(RegistryPolicies.PeopleWrite);
    }

    /// <summary>
    /// Lists all people ordered by display name.
    /// </summary>
    private static async Task<IResult> ListAsync(RegistryDbContext db, CancellationToken cancellationToken) =>
        TypedResults.Ok(await db.Persons.AsNoTracking()
            .OrderBy(p => p.DisplayName)
            .Select(p => p.ToResponse())
            .ToListAsync(cancellationToken));

    /// <summary>
    /// Returns one person.
    /// </summary>
    private static async Task<IResult> GetAsync(Guid id, RegistryDbContext db, CancellationToken cancellationToken) =>
        await db.Persons.FindAsync([id], cancellationToken) is { } person
            ? TypedResults.Ok(person.ToResponse())
            : ApiProblems.NotFound("person", id);

    /// <summary>
    /// Creates a person. Binding them to a sign-in identity needs people synchronisation (pipeline or identity
    /// administrator), because separation of duties resolves callers by that subject.
    /// </summary>
    private static async Task<IResult> CreateAsync(
        PersonRequest request, ClaimsPrincipal user, IAuthorizationService authorization, RegistryDbContext db, CancellationToken cancellationToken)
    {
        var person = new Person(request.DisplayName, request.Email, request.IdentityProviderId, request.IdentityProviderSubject, request.Active);
        if ((person.IdentityProviderId is not null || person.IdentityProviderSubject is not null) && !await MaySyncPeopleAsync(user, authorization))
        {
            return ApiProblems.Forbidden(PeopleSyncRequired);
        }

        db.Persons.Add(person);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/v1/persons/{person.Id}", person.ToResponse());
    }

    /// <summary>
    /// Replaces a person's details. Editors may change the name and email; changing the sign-in identity or the active
    /// flag (reactivating a departed person included) needs people synchronisation.
    /// </summary>
    private static async Task<IResult> UpdateAsync(
        Guid id, PersonRequest request, ClaimsPrincipal user, IAuthorizationService authorization, RegistryDbContext db, CancellationToken cancellationToken)
    {
        if (await db.Persons.FindAsync([id], cancellationToken) is not { } person) return ApiProblems.NotFound("person", id);
        if (person.ChangesIdentityOrStatus(request.IdentityProviderId, request.IdentityProviderSubject, request.Active) && !await MaySyncPeopleAsync(user, authorization))
        {
            return ApiProblems.Forbidden(PeopleSyncRequired);
        }

        person.Update(request.DisplayName, request.Email, request.IdentityProviderId, request.IdentityProviderSubject, request.Active);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(person.ToResponse());
    }

    /// <summary>
    /// Returns whether the caller may synchronise people (<see cref="RegistryPolicies.PeopleSync"/>).
    /// </summary>
    private static async Task<bool> MaySyncPeopleAsync(ClaimsPrincipal user, IAuthorizationService authorization) =>
        (await authorization.AuthorizeAsync(user, RegistryPolicies.PeopleSync)).Succeeded;
}
