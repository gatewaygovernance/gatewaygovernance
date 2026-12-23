using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

namespace Platform.Configuration.Hosting;

/// <summary>
/// OpenAPI descriptions of a service's HTTP API (docs/api). The description is generated from the endpoints
/// themselves, and published as <c>docs/api/openapi/&lt;service&gt;.json</c>, which each service's tests keep in step
/// with the code. A running service serves it at <c>/openapi/v1.json</c> only when <c>OpenApi:Enabled</c> is true, so
/// production does not advertise its surface by default.
/// </summary>
public static partial class PlatformOpenApi
{
    /// <summary>Setting that serves the description.</summary>
    public const string EnabledKey = "OpenApi:Enabled";

    /// <summary>Path of the served description.</summary>
    public const string Path = "/openapi/v1.json";

    /// <summary>
    /// Registers the description.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="title">API title.</param>
    /// <param name="description">What the API is for (Markdown).</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddPlatformOpenApi(this IServiceCollection services, string title, string description)
    {
        services.AddOpenApi(options => options.AddOperationTransformer((operation, context, _) =>
        {
            var api = context.Description;
            var metadata = api.ActionDescriptor.EndpointMetadata;
            operation.OperationId ??= OperationId(api.HttpMethod, api.RelativePath);
            operation.Summary ??= metadata.OfType<MethodInfo>().FirstOrDefault() is { } handler && !handler.Name.Contains('<')
                ? Sentence(handler.Name, api.RelativePath)
                : $"{api.HttpMethod} /{RouteConstraint().Replace(api.RelativePath ?? string.Empty, string.Empty)}";
            if (metadata.OfType<IAuthorizeData>().Any() && !metadata.OfType<IAllowAnonymous>().Any())
            {
                var policies = metadata.OfType<IAuthorizeData>().Select(a => a.Policy).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
                var requirement = policies.Count == 0 ? "Requires an authenticated caller." : $"Requires the {string.Join(" and ", policies.Select(p => $"`{p}`"))} {(policies.Count == 1 ? "policy" : "policies")} (see the API guide for their roles).";
                operation.Description = string.IsNullOrEmpty(operation.Description) ? requirement : $"{operation.Description}\n\n{requirement}";
                operation.Responses ??= [];
                operation.Responses.TryAdd("401", new OpenApiResponse { Description = "No valid access token." });
                operation.Responses.TryAdd("403", new OpenApiResponse { Description = "The token lacks the role this operation needs." });
            }

            return Task.CompletedTask;
        }).AddDocumentTransformer((document, _, _) =>
        {
            document.Info = new OpenApiInfo
            {
                Title = title,
                Version = "v1",
                Description = description,
                License = new OpenApiLicense { Name = "GatewayGovernance Source-Available License 1.0", Identifier = "LicenseRef-GatewayGovernance-1.0" },
            };
            document.Servers = [new OpenApiServer { Url = "/", Description = "The service's own address (in-cluster, or through the ingress)." }];
            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes["bearer"] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                Description = "An access token from a trusted identity provider for this API's audience; app roles in the roles claim.",
            };
            document.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("bearer", document)] = [] }];
            return Task.CompletedTask;
        }));
        return services;
    }

    /// <summary>
    /// A stable, unique operation id from the method and route: <c>GET v1/agents/{agentId}</c> is <c>get_v1_agents_agentId</c>.
    /// </summary>
    /// <param name="method">HTTP method.</param>
    /// <param name="route">Relative route.</param>
    /// <returns>The id.</returns>
    public static string OperationId(string? method, string? route) =>
        $"{method?.ToLowerInvariant()}_{NonIdentifier().Replace(RouteConstraint().Replace(route ?? string.Empty, string.Empty), "_").Trim('_')}";

    /// <summary>
    /// A summary from a handler name: <c>ListAgentsAsync</c> is <c>List agents</c>. A one-word handler takes the
    /// route's last literal segment: <c>List</c> on <c>v1/agents/{id}/risk-assessments</c> is <c>List risk assessments</c>.
    /// </summary>
    /// <param name="name">Handler method name.</param>
    /// <param name="route">Relative route, if any.</param>
    /// <returns>The summary.</returns>
    public static string Sentence(string name, string? route = null)
    {
        var words = WordBoundary().Split(name.EndsWith("Async", StringComparison.Ordinal) ? name[..^5] : name).ToList();
        var nouns = (route ?? string.Empty).Split('/').Where(s => s.Length > 0 && !s.StartsWith('{') && !VersionSegment().IsMatch(s)).ToList();
        if (words.Count == 1 && nouns.Count > 0)
        {
            var noun = nouns[^1].Equals(words[0], StringComparison.OrdinalIgnoreCase) && nouns.Count > 1 ? nouns[^2] : nouns[^1];
            words.Add(noun.Replace('-', ' '));
        }

        return string.Join(' ', words.Select((w, i) => i == 0 ? w : w.ToLowerInvariant()));
    }

    /// <summary>
    /// Serves the description at <see cref="Path"/> when <see cref="EnabledKey"/> is true.
    /// </summary>
    /// <param name="app">Application.</param>
    /// <param name="configuration">Configuration.</param>
    /// <returns>The application for chaining.</returns>
    public static IEndpointRouteBuilder MapPlatformOpenApi(this IEndpointRouteBuilder app, IConfiguration configuration)
    {
        if (configuration.GetValue<bool>(EnabledKey)) app.MapOpenApi(Path).AllowAnonymous();
        return app;
    }

    [GeneratedRegex(":[^}]+")]
    private static partial Regex RouteConstraint();

    [GeneratedRegex("[^A-Za-z0-9]+")]
    private static partial Regex NonIdentifier();

    [GeneratedRegex("^v[0-9]+$")]
    private static partial Regex VersionSegment();

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])")]
    private static partial Regex WordBoundary();
}
