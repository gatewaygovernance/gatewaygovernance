using System.Diagnostics;
using McpServer.Sdk.Pipeline;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Platform.Observability;

namespace McpServer.Sdk.Upstream;

/// <summary>
/// Domain systems are reached through their service APIs only (MS-I02), with the standard resilience policies
/// (MS-N06): timeouts, retries with jitter and a circuit breaker. Each call's time is measured and reported separately
/// from the connector's own (MS-N01), and the trace continues into the domain system.
/// </summary>
public static class UpstreamExtensions
{
    /// <summary>
    /// Registers a typed client for a domain system's service API.
    /// </summary>
    /// <typeparam name="TClient">Typed client.</typeparam>
    /// <param name="services">Service collection.</param>
    /// <param name="baseAddress">Service API base address.</param>
    /// <param name="configure">Optional resilience tuning.</param>
    /// <returns>The client builder, for adding a credential handler.</returns>
    public static IHttpClientBuilder AddUpstream<TClient>(this IServiceCollection services, Uri baseAddress, Action<HttpStandardResilienceOptions>? configure = null)
        where TClient : class
    {
        services.AddHttpContextAccessor();
        services.AddTransient<UpstreamTimingHandler>();
        var builder = services.AddHttpClient<TClient>(client => client.BaseAddress = baseAddress)
            .AddHttpMessageHandler<UpstreamTimingHandler>();
        builder.AddStandardResilienceHandler(options => configure?.Invoke(options));
        return builder;
    }
}

/// <summary>
/// Records the time of each attempt toward a domain system on the current call, and marks the call when the domain
/// system failed, so the outcome is classed <c>upstream</c> rather than a connector failure.
/// </summary>
/// <param name="http">HTTP context accessor.</param>
public sealed class UpstreamTimingHandler(IHttpContextAccessor http) : DelegatingHandler
{
    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        TraceContextPropagation.Inject(request);
        var call = McpCall.Of(http.HttpContext);
        var started = Stopwatch.GetTimestamp();
        var failed = true;
        try
        {
            var response = await base.SendAsync(request, cancellationToken);
            failed = (int)response.StatusCode >= 500;
            return response;
        }
        finally
        {
            call?.AddUpstream(Stopwatch.GetElapsedTime(started), failed);
        }
    }
}
