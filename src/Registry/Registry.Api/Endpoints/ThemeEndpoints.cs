using Microsoft.EntityFrameworkCore;
using Registry.Api.Application;
using Registry.Api.Errors;
using Registry.Api.Mapping;
using Registry.Api.Security;
using Registry.Contracts.Themes;
using Registry.Domain.Themes;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Endpoints;

/// <summary>
/// CRUD endpoints for the business theme taxonomy (<c>/v1/themes</c>, RG-F05).
/// </summary>
public static class ThemeEndpoints
{
    /// <summary>
    /// Maps the theme endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapThemeEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/themes").WithTags("Themes");
        group.MapGet("/", ListAsync);
        group.MapGet("/{id:guid}", GetAsync);
        group.MapPost("/", CreateAsync).RequireAuthorization(RegistryPolicies.Write);
        group.MapPut("/{id:guid}", UpdateAsync).RequireAuthorization(RegistryPolicies.Write);
    }

    /// <summary>
    /// Lists all themes ordered by name.
    /// </summary>
    private static async Task<IResult> ListAsync(RegistryDbContext db, CancellationToken cancellationToken) =>
        TypedResults.Ok(await db.Themes.AsNoTracking()
            .OrderBy(t => t.Name)
            .Select(t => t.ToResponse())
            .ToListAsync(cancellationToken));

    /// <summary>
    /// Returns one theme.
    /// </summary>
    private static async Task<IResult> GetAsync(Guid id, RegistryDbContext db, CancellationToken cancellationToken) =>
        await db.Themes.FindAsync([id], cancellationToken) is { } theme
            ? TypedResults.Ok(theme.ToResponse())
            : ApiProblems.NotFound("theme", id);

    /// <summary>
    /// Creates a theme under an existing parent (or as a root).
    /// </summary>
    private static async Task<IResult> CreateAsync(ThemeRequest request, RegistryDbContext db, CancellationToken cancellationToken)
    {
        var theme = new BusinessTheme(request.Name, request.ParentThemeId, request.Description);
        (await LoadTreeAsync(db, cancellationToken)).EnsureValidParent(theme.Id, request.ParentThemeId);

        db.Themes.Add(theme);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/v1/themes/{theme.Id}", theme.ToResponse());
    }

    /// <summary>
    /// Updates a theme, rejecting parents that would create a cycle.
    /// </summary>
    private static async Task<IResult> UpdateAsync(Guid id, ThemeRequest request, RegistryDbContext db, CancellationToken cancellationToken)
    {
        var tree = await LoadTreeAsync(db, cancellationToken);
        if (!tree.Themes.TryGetValue(id, out var theme)) return ApiProblems.NotFound("theme", id);

        tree.EnsureValidParent(id, request.ParentThemeId);
        theme.Update(request.Name, request.ParentThemeId, request.Description);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(theme.ToResponse());
    }

    /// <summary>
    /// Loads every theme (tracked) into a hierarchy view.
    /// </summary>
    private static async Task<ThemeTree> LoadTreeAsync(RegistryDbContext db, CancellationToken cancellationToken) =>
        new(await db.Themes.ToListAsync(cancellationToken));
}
