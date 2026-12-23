using System.Data.Common;
using System.Globalization;
using Microsoft.Extensions.Options;
using Observability.Api.Ingestion;
using Observability.Api.Security;
using Observability.Core.Ingestion;
using Observability.Core.Otlp;
using Observability.Core.Security;

namespace Observability.Api.Endpoints;

/// <summary>
/// The OTLP/HTTP trace receiver (OB-I01, CP-I01). Responses follow the OTLP specification: 200 with a partial success
/// for rejected spans, 400 for a body that is not an export, and 503 with <c>Retry-After</c> when the service is
/// saturated or its store is unavailable, which exporters retry.
/// </summary>
public static class OtlpEndpoints
{
    /// <summary>
    /// Maps the receiver.
    /// </summary>
    /// <param name="app">Application.</param>
    public static void MapOtlpEndpoints(this IEndpointRouteBuilder app) =>
        app.MapPost("/v1/traces", IngestAsync).RequireAuthorization(ObservabilityPolicies.Ingest).WithTags("Ingestion");

    /// <summary>
    /// Ingests one export.
    /// </summary>
    private static async Task<IResult> IngestAsync(HttpRequest request, IngestionService ingestion, IOptions<ObservabilityOptions> options, CancellationToken cancellationToken)
    {
        var json = OtlpDecoder.IsJson(request.ContentType);
        if (!json && request.ContentType?.StartsWith(OtlpDecoder.Protobuf, StringComparison.OrdinalIgnoreCase) != true) return TypedResults.StatusCode(StatusCodes.Status415UnsupportedMediaType);

        using var buffer = new MemoryStream();
        await request.Body.CopyToAsync(buffer, cancellationToken);
        var workload = !request.HttpContext.User.IsInRole(ObservabilityRoles.Ingest);
        IngestResult result;
        try
        {
            result = await ingestion.IngestAsync(buffer.ToArray(), request.ContentType, workload, cancellationToken);
        }
        catch (FormatException)
        {
            return TypedResults.BadRequest();
        }
        catch (DbException)
        {
            return RetryLater(request.HttpContext, options.Value);
        }

        if (!result.Accepted) return RetryLater(request.HttpContext, options.Value);
        var body = OtlpDecoder.Response(result.Rejected, result.Rejected > 0 ? "Spans need 16-byte trace ids, 8-byte span ids, a name and an end after the start." : null, json);
        return TypedResults.Bytes(body, json ? OtlpDecoder.Json : OtlpDecoder.Protobuf);
    }

    /// <summary>
    /// A retryable refusal.
    /// </summary>
    private static IResult RetryLater(HttpContext context, ObservabilityOptions options)
    {
        context.Response.Headers.RetryAfter = options.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}
