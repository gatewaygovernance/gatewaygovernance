using System.Text.Json.Nodes;
using Gateway.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using Platform.Identity;
using Platform.Identity.Providers;
using Platform.Identity.Providers.Scopes;

namespace Gateway.Transport.Endpoints;

/// <summary>
/// OAuth 2.0 Protected Resource Metadata (RFC 9728) as required by the MCP authorization specification, so standard MCP
/// clients can discover which authorization servers issue agent tokens for the gateway and which scopes those tokens
/// must carry (token-scopes).
/// </summary>
public static class ProtectedResourceMetadata
{
    /// <summary>Well-known path.</summary>
    public const string Path = "/.well-known/oauth-protected-resource";

    /// <summary>
    /// Maps the anonymous metadata endpoint.
    /// </summary>
    /// <param name="app">Route builder.</param>
    /// <returns>The route builder for chaining.</returns>
    public static IEndpointRouteBuilder MapProtectedResourceMetadata(this IEndpointRouteBuilder app)
    {
        app.MapGet(Path, (IdentityProviderRegistry providers, IOptions<GatewayOptions> options) =>
        {
            var actorProviders = providers.Providers.Where(p => p.Roles.Contains(TokenRole.Actor)).ToList();
            var issuers = actorProviders.SelectMany(p => p.Issuers).Distinct();
            var scopes = actorProviders.OfType<ScopeEnforcingIdentityProvider>().SelectMany(p => p.RequiredScopes).Distinct();
            return Results.Json(new JsonObject
            {
                ["resource"] = $"{options.Value.PublicBaseUrl.TrimEnd('/')}{McpEndpoints.Path}",
                ["authorization_servers"] = JsonArrayOf(issuers),
                ["scopes_supported"] = JsonArrayOf(scopes),
                ["bearer_methods_supported"] = new JsonArray("header"),
            });
        }).AllowAnonymous().WithTags("Discovery").WithSummary("OAuth protected resource metadata (RFC 9728): accepted issuers and scopes");
        return app;
    }

    /// <summary>
    /// Builds a JSON array of strings.
    /// </summary>
    private static JsonArray JsonArrayOf(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode?)JsonValue.Create(v))]);
}
