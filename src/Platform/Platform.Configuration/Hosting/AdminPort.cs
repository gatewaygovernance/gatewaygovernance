using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Platform.Configuration.Hosting;

/// <summary>
/// Keeps an admin plane on its own listener (admin-mfa). Admin endpoints match only requests that arrived on the admin
/// port's socket (<see cref="ConnectionInfo.LocalPort"/>), never by the client-controlled <c>Host</c> header, so on the
/// data-plane port they do not exist (404) whatever the request claims. The host must also listen on the admin port
/// (<c>ASPNETCORE_HTTP_PORTS</c> lists both ports).
/// </summary>
public static class AdminPort
{
    /// <summary>
    /// Registers the routing policy that enforces <see cref="RequireAdminPort{TBuilder}"/>.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddAdminPortRouting(this IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<MatcherPolicy, AdminPortMatcherPolicy>());
        return services;
    }

    /// <summary>
    /// Restricts endpoints to requests received on the admin port.
    /// </summary>
    /// <typeparam name="TBuilder">Endpoint or group builder.</typeparam>
    /// <param name="builder">Builder.</param>
    /// <param name="port">Admin port.</param>
    /// <returns>The builder for chaining.</returns>
    /// <exception cref="InvalidOperationException">When the endpoints are built without <see cref="AddAdminPortRouting"/>, which would leave them unrestricted.</exception>
    public static TBuilder RequireAdminPort<TBuilder>(this TBuilder builder, int port)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.Add(endpoint =>
        {
            if (!endpoint.ApplicationServices.GetServices<MatcherPolicy>().OfType<AdminPortMatcherPolicy>().Any())
            {
                throw new InvalidOperationException($"Admin endpoints require {nameof(AddAdminPortRouting)}; without it they would answer on every port.");
            }

            endpoint.Metadata.Add(new AdminPortMetadata(port));
        });
        return builder;
    }
}

/// <summary>
/// Marks an endpoint as answering only on the admin port.
/// </summary>
/// <param name="Port">Admin port.</param>
internal sealed record AdminPortMetadata(int Port);

/// <summary>
/// Drops admin endpoints from the candidates of a request that did not arrive on their port, so routing finds no
/// endpoint and answers 404 before authentication runs.
/// </summary>
internal sealed class AdminPortMatcherPolicy : MatcherPolicy, IEndpointSelectorPolicy
{
    /// <inheritdoc />
    public override int Order => 0;

    /// <inheritdoc />
    public bool AppliesToEndpoints(IReadOnlyList<Endpoint> endpoints) =>
        endpoints.Any(e => e.Metadata.GetMetadata<AdminPortMetadata>() is not null);

    /// <inheritdoc />
    public Task ApplyAsync(HttpContext httpContext, CandidateSet candidates)
    {
        for (var i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].Endpoint.Metadata.GetMetadata<AdminPortMetadata>() is { } admin && httpContext.Connection.LocalPort != admin.Port)
            {
                candidates.SetValidity(i, false);
            }
        }

        return Task.CompletedTask;
    }
}
