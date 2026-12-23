using Gateway.Audit;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Platform.Audit;
using Platform.State;
using StackExchange.Redis;

namespace Gateway.Host;

/// <summary>
/// Readiness during shutdown (plan item 6.3): once the host starts stopping, the pod reports not ready so the load
/// balancer stops sending new requests while in-flight requests finish (zero-downtime rollouts).
/// </summary>
/// <param name="lifetime">Application lifetime.</param>
public sealed class DrainHealthCheck(IHostApplicationLifetime lifetime) : IHealthCheck
{
    /// <inheritdoc />
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(lifetime.ApplicationStopping.IsCancellationRequested
            ? HealthCheckResult.Unhealthy("Draining for shutdown.")
            : HealthCheckResult.Healthy());
}

/// <summary>
/// Readiness of the shared state store (sessions, policy cache, enforcement, rate limits): a replica that cannot reach
/// Redis cannot make safe decisions and is taken out of rotation.
/// </summary>
/// <param name="services">Service provider (Redis is resolved only when selected).</param>
/// <param name="options">State options.</param>
public sealed class StateStoreHealthCheck(IServiceProvider services, IOptions<StateStoreOptions> options) : IHealthCheck
{
    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!options.Value.UseRedis()) return HealthCheckResult.Healthy("In-memory state (development).");
        try
        {
            var latency = await services.GetRequiredService<IConnectionMultiplexer>().GetDatabase().PingAsync();
            return HealthCheckResult.Healthy($"Redis ping {latency.TotalMilliseconds:F1} ms.");
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            return HealthCheckResult.Unhealthy("Redis is unreachable.");
        }
    }
}

/// <summary>
/// Audit pipeline health: degraded (visible, alerting) while the audit backlog is over its threshold. Not a readiness
/// failure: every replica shares the pipeline, and requests already fail closed with <c>audit_unavailable</c>.
/// </summary>
/// <param name="audit">Audit sink.</param>
public sealed class AuditPipelineHealthCheck([FromKeyedServices(GatewayAuditServiceCollectionExtensions.AuditSection)] EventSink audit) : IHealthCheck
{
    /// <inheritdoc />
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(audit.IsAccepting
            ? HealthCheckResult.Healthy($"Audit backlog {audit.Backlog}.")
            : HealthCheckResult.Degraded($"Audit backlog {audit.Backlog} is over the fail-closed threshold."));
}

/// <summary>
/// Response hardening for every gateway response: no caching of tool results anywhere on the path, no MIME sniffing,
/// no referrer leakage.
/// </summary>
public static class SecurityHeaders
{
    /// <summary>
    /// Adds the headers to every response.
    /// </summary>
    /// <param name="app">Application.</param>
    /// <returns>The application for chaining.</returns>
    public static IApplicationBuilder UseGatewaySecurityHeaders(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.CacheControl = "no-store";
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            return Task.CompletedTask;
        });
        await next();
    });
}
