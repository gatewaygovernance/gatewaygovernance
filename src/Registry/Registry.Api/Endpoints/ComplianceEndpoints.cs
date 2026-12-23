using Registry.Api.Mapping;
using Registry.Domain.Compliance;

namespace Registry.Api.Endpoints;

/// <summary>
/// Exposes the composed rule set of the active compliance profiles (<c>GET /v1/compliance</c>) so gateways and UIs use
/// the same vocabulary (categories, data classes, personas, detectors) as the registry.
/// </summary>
public static class ComplianceEndpoints
{
    /// <summary>
    /// Maps the compliance endpoint.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapComplianceEndpoints(this RouteGroupBuilder v1) =>
        v1.MapGet("/compliance", (ComplianceContext compliance) => TypedResults.Ok(compliance.ToDto()))
            .WithTags("Compliance");
}
