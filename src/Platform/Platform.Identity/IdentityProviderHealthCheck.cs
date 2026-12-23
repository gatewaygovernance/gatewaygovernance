using Microsoft.Extensions.Diagnostics.HealthChecks;
using Platform.Identity.Providers;

namespace Platform.Identity;

/// <summary>
/// Readiness check: every configured identity provider can fetch its metadata and signing keys. A gateway that cannot
/// validate tokens must not receive traffic.
/// </summary>
/// <param name="registry">Identity provider registry.</param>
public sealed class IdentityProviderHealthCheck(IdentityProviderRegistry registry) : IHealthCheck
{
    /// <summary>
    /// Checks all providers.
    /// </summary>
    /// <param name="context">Health check context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Healthy when all providers are healthy; unhealthy otherwise.</returns>
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var results = await Task.WhenAll(registry.Providers.Select(p => p.CheckHealthAsync(cancellationToken)));
        var data = results.ToDictionary(r => r.ProviderId, r => (object)r.Detail);
        return results.All(r => r.Healthy)
            ? HealthCheckResult.Healthy("All identity providers reachable.", data)
            : HealthCheckResult.Unhealthy("One or more identity providers are unreachable.", data: data);
    }
}
