using Platform.Controls;
using Registry.Api.Security;

namespace Registry.Api.Endpoints;

/// <summary>
/// Maps the versioned registry API. Every route requires an authenticated caller with a registry role; mutating routes
/// add stricter policies.
/// </summary>
public static class RegistryEndpoints
{
    /// <summary>
    /// Maps all <c>/v1</c> endpoint groups.
    /// </summary>
    /// <param name="app">Route builder.</param>
    /// <returns>The route builder for chaining.</returns>
    public static IEndpointRouteBuilder MapRegistryEndpoints(this IEndpointRouteBuilder app)
    {
        var v1 = app.MapGroup("/v1").RequireAuthorization(RegistryPolicies.Read);

        v1.MapPersonEndpoints();
        v1.MapPersonaEndpoints();
        v1.MapThemeEndpoints();
        v1.MapVendorEndpoints();
        v1.MapAgentEndpoints();
        v1.MapAgentTransitionEndpoints();
        v1.MapRiskAssessmentEndpoints();
        v1.MapAttestationEndpoints();
        v1.MapComplianceEndpoints();
        v1.MapReportEndpoints();
        v1.MapAuditEndpoints();
        v1.MapImportEndpoints();
        v1.MapCatalogEndpoints();
        v1.MapContractEndpoints();
        v1.MapContractWorkflowEndpoints();
        v1.MapBreakGlassEndpoints();
        v1.MapControlExceptionEndpoints();
        v1.MapLifecycleEndpoints();
        v1.MapRetirementEndpoints();
        v1.MapMeEndpoints();
        v1.MapEvaluationEndpoints();
        v1.MapModelEndpoints();
        v1.MapGatewayCredentialEndpoints();
        v1.MapOnboardingEndpoints();
        v1.MapGet("/controls", (IControls controls) => TypedResults.Ok(controls.Report()))
            .WithTags("Controls")
            .RequireAuthorization(RegistryPolicies.AuditRead);

        app.MapGatewayEndpoints();
        app.MapSelfEndpoints();
        return app;
    }
}
