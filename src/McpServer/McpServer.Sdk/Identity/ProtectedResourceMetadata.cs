using System.Text.Json.Nodes;
using McpServer.Sdk.Governance;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Platform.Identity;
using Platform.Identity.Providers;
using Platform.Policy;

namespace McpServer.Sdk.Identity;

/// <summary>
/// OAuth 2.0 protected-resource metadata (RFC 9728, MS-01): the resource is this server's audience, the authorization
/// servers are the trusted issuers that vouch for the person (the HI-04 issuer set), and the scopes are the tools'
/// scopes. Published at the root well-known path and at the path-suffixed one the MCP authorization specification uses.
/// </summary>
public static class ProtectedResourceMetadata
{
    /// <summary>Well-known path prefix.</summary>
    public const string WellKnown = "/.well-known/oauth-protected-resource";

    /// <summary>
    /// Returns the metadata path for an MCP endpoint path.
    /// </summary>
    /// <param name="mcpPath">MCP endpoint path.</param>
    /// <returns>The path-suffixed metadata path.</returns>
    public static string PathFor(string mcpPath) => WellKnown + mcpPath;

    /// <summary>
    /// Maps the metadata endpoints.
    /// </summary>
    /// <param name="endpoints">Endpoint builder.</param>
    /// <param name="mcpPath">MCP endpoint path.</param>
    /// <returns>The builder for chaining.</returns>
    public static IEndpointRouteBuilder MapProtectedResourceMetadata(this IEndpointRouteBuilder endpoints, string mcpPath)
    {
        IResult Handle(HttpContext http) => Results.Json(
            Build(
                http.RequestServices.GetRequiredService<IOptions<ConnectorOptions>>().Value,
                http.RequestServices.GetRequiredService<IdentityProviderRegistry>(),
                http.RequestServices.GetRequiredService<ToolCatalog>()),
            contentType: "application/json");

        endpoints.MapGet(WellKnown, Handle);
        endpoints.MapGet(PathFor(mcpPath), Handle);
        return endpoints;
    }

    /// <summary>
    /// Builds the metadata document.
    /// </summary>
    /// <param name="options">Connector options.</param>
    /// <param name="providers">Trusted identity providers.</param>
    /// <param name="catalog">Governed tools.</param>
    /// <returns>The document.</returns>
    public static JsonObject Build(ConnectorOptions options, IdentityProviderRegistry providers, ToolCatalog catalog)
    {
        var role = options.Forwarding == CredentialForwardingNames.TokenExchange ? TokenRole.Subject : TokenRole.Actor;
        var issuers = providers.Providers.Where(p => p.Roles.Contains(role)).SelectMany(p => p.Issuers).Distinct(StringComparer.Ordinal);
        var scopes = catalog.Tools.Select(t => t.Governance.RequiredScope).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        return new JsonObject
        {
            ["resource"] = options.Audience,
            ["resource_name"] = options.Name,
            ["authorization_servers"] = new JsonArray([.. issuers.Select(i => (JsonNode)JsonValue.Create(i))]),
            ["scopes_supported"] = new JsonArray([.. scopes.Select(s => (JsonNode)JsonValue.Create(s))]),
            ["bearer_methods_supported"] = new JsonArray("header"),
        };
    }
}
