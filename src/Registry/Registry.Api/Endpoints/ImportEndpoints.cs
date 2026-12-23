using Microsoft.AspNetCore.Authorization;
using Registry.Api.Application.Import;
using Registry.Api.Security;

namespace Registry.Api.Endpoints;

/// <summary>
/// Bulk import for the registration campaign (<c>POST /v1/import?dryRun=true</c>). Accepts a YAML or JSON body.
/// Returns 200 when applied (or dry-run clean) and 422 when any item failed, in which case nothing was saved.
/// </summary>
public static class ImportEndpoints
{
    /// <summary>Largest accepted import document.</summary>
    private const long MaxDocumentBytes = 5 * 1024 * 1024;

    /// <summary>
    /// Maps the import endpoint.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapImportEndpoints(this RouteGroupBuilder v1) =>
        v1.MapPost("/import", ImportAsync)
            .WithTags("Import")
            .RequireAuthorization(RegistryPolicies.Write);

    /// <summary>
    /// Reads the raw request body and runs the import.
    /// </summary>
    private static async Task<IResult> ImportAsync(
        HttpRequest request, ImportService importer, IAuthorizationService authorization, bool? dryRun, CancellationToken cancellationToken)
    {
        if (request.ContentLength > MaxDocumentBytes)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "The import document is too large.");
        }

        using var reader = new StreamReader(request.Body);
        var document = await reader.ReadToEndAsync(cancellationToken);
        var maySyncPeople = (await authorization.AuthorizeAsync(request.HttpContext.User, RegistryPolicies.PeopleSync)).Succeeded;
        var result = await importer.RunAsync(document, dryRun ?? false, maySyncPeople, cancellationToken);

        return result.Errors.Count == 0
            ? TypedResults.Ok(result)
            : TypedResults.UnprocessableEntity(result);
    }
}
