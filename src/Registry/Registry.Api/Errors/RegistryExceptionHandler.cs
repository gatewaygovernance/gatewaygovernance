using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Registry.Domain.Common;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Errors;

/// <summary>
/// Converts known exceptions into RFC 7807 problem responses with machine-readable details:
/// domain rule violations (422), uniqueness and concurrency conflicts (409), and malformed documents (400).
/// </summary>
/// <param name="problemDetails">Problem details writer.</param>
public sealed class RegistryExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    /// <summary>
    /// Writes a problem response for recognized exceptions; other exceptions fall through to the default handler.
    /// </summary>
    /// <param name="httpContext">Current request.</param>
    /// <param name="exception">Unhandled exception.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> when the exception was handled.</returns>
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var problem = ToProblem(exception);
        if (problem is null) return false;

        httpContext.Response.StatusCode = problem.Status!.Value;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem,
            Exception = exception,
        });
    }

    /// <summary>
    /// Maps an exception to problem details, or <c>null</c> when it is not a recognized client error.
    /// </summary>
    private static ProblemDetails? ToProblem(Exception exception) => exception switch
    {
        DomainRuleException rule => new ProblemDetails
        {
            Status = StatusCodes.Status422UnprocessableEntity,
            Title = "The request violates registry rules.",
            Detail = rule.Message,
            Extensions = { ["violations"] = rule.Violations },
        },
        DbUpdateConcurrencyException => new ProblemDetails
        {
            Status = StatusCodes.Status409Conflict,
            Title = "The resource was changed by another request.",
            Detail = "Reload the resource and retry.",
        },
        _ when PostgresErrors.IsUniqueViolation(exception) => new ProblemDetails
        {
            Status = StatusCodes.Status409Conflict,
            Title = "A resource with the same unique key already exists.",
        },
        InvalidDataException invalid => new ProblemDetails
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "The document could not be read.",
            Detail = invalid.Message,
        },
        _ => null,
    };
}
