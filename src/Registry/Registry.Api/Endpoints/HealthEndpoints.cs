using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace Registry.Api.Endpoints;

/// <summary>
/// Kubernetes probes: <c>/healthz</c> (process is alive) and <c>/readyz</c> (dependencies such as the database are reachable).
/// </summary>
public static class HealthEndpoints
{
    /// <summary>Tag applied to health checks that gate readiness.</summary>
    public const string ReadinessTag = "ready";

    /// <summary>
    /// Maps the anonymous liveness and readiness endpoints.
    /// </summary>
    /// <param name="app">Route builder.</param>
    /// <returns>The route builder for chaining.</returns>
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/readyz", new HealthCheckOptions { Predicate = check => check.Tags.Contains(ReadinessTag) }).AllowAnonymous();
        return app;
    }
}
