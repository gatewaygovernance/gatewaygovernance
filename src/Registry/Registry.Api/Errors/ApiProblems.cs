namespace Registry.Api.Errors;

/// <summary>
/// Factory methods for the problem responses endpoints return directly (as opposed to exceptions).
/// </summary>
public static class ApiProblems
{
    /// <summary>
    /// 404 for a resource that does not exist.
    /// </summary>
    /// <param name="resource">Resource kind, e.g. <c>agent</c>.</param>
    /// <param name="id">Requested identifier.</param>
    /// <returns>A problem result.</returns>
    public static IResult NotFound(string resource, object id) =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: $"The {resource} '{id}' was not found.");

    /// <summary>
    /// 403 for an authenticated caller lacking a specific role required by the operation.
    /// </summary>
    /// <param name="detail">Explanation of the missing permission.</param>
    /// <returns>A problem result.</returns>
    public static IResult Forbidden(string detail) =>
        TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "The caller is not permitted to perform this action.", detail: detail);
}
