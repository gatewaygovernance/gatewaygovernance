using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Protocol;
using Gateway.Policy.Authorization;
using Gateway.Routing.Manifests;
using Microsoft.Extensions.Options;
using Platform.Policy;

namespace Gateway.Routing.Handlers;

/// <summary>
/// <c>prompts/list</c>: the caller's granted prompts (MG-F02), described from the registry's pinned catalog rather than
/// live backends, without any the backend no longer advertises as pinned.
/// </summary>
/// <param name="manifests">Manifest verifier.</param>
/// <param name="options">Gateway options (list freshness hint).</param>
/// <param name="clock">Time source.</param>
public sealed class PromptsListHandler(ManifestVerifier manifests, IOptions<GatewayOptions> options, TimeProvider clock) : IMcpMethodHandler
{
    /// <inheritdoc />
    public string Method => "prompts/list";

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> HandleAsync(GatewayContext context)
    {
        var view = new PromptView(context.RequiredPolicy, context.Subject?.Persona, clock.GetUtcNow());
        var visible = view.Prompts.ToList();
        var withheld = await manifests.WithheldByServerAsync(visible.Select(p => p.Value.Server), CapabilityKinds.Prompt, context.Http.RequestAborted);
        var prompts = visible
            .Where(p => !withheld[p.Value.Server.Key].Contains(p.Value.Entry.Name))
            .Select(p => (JsonNode?)Describe(p.Key, p.Value.Entry))
            .ToArray();

        return CatalogListing.Result(context, "prompts", prompts, options.Value.ListResultTtl);
    }

    /// <summary>
    /// The MCP prompt descriptor.
    /// </summary>
    private static JsonObject Describe(string exposedName, CatalogPromptDto prompt)
    {
        var descriptor = new JsonObject { ["name"] = exposedName };
        if (prompt.Description is { } description) descriptor["description"] = description;
        descriptor["arguments"] = new JsonArray(prompt.Arguments.Select(a =>
        {
            var argument = new JsonObject { ["name"] = a.Name };
            if (a.Description is { } text) argument["description"] = text;
            argument["required"] = a.Required;
            return (JsonNode?)argument;
        }).ToArray());
        return descriptor;
    }
}

/// <summary>
/// <c>resources/list</c>: the caller's granted static resources, from the pinned catalog. Servers' own, possibly
/// dynamic, resource lists are never forwarded: an agent can only learn of URIs the registry reviewed.
/// </summary>
/// <param name="manifests">Manifest verifier.</param>
/// <param name="options">Gateway options (list freshness hint).</param>
/// <param name="clock">Time source.</param>
public sealed class ResourcesListHandler(ManifestVerifier manifests, IOptions<GatewayOptions> options, TimeProvider clock) : IMcpMethodHandler
{
    /// <inheritdoc />
    public string Method => "resources/list";

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> HandleAsync(GatewayContext context)
    {
        var resources = new ResourceView(context.RequiredPolicy, context.Subject?.Persona, clock.GetUtcNow()).Static.ToList();
        var items = await CatalogListing.DescribeResourcesAsync(manifests, resources, "uri", r => r.Uri!, context);
        return CatalogListing.Result(context, "resources", items, options.Value.ListResultTtl);
    }
}

/// <summary>
/// <c>resources/templates/list</c>: the caller's granted resource templates, from the pinned catalog.
/// </summary>
/// <param name="manifests">Manifest verifier.</param>
/// <param name="options">Gateway options (list freshness hint).</param>
/// <param name="clock">Time source.</param>
public sealed class ResourceTemplatesListHandler(ManifestVerifier manifests, IOptions<GatewayOptions> options, TimeProvider clock) : IMcpMethodHandler
{
    /// <inheritdoc />
    public string Method => "resources/templates/list";

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> HandleAsync(GatewayContext context)
    {
        var templates = new ResourceView(context.RequiredPolicy, context.Subject?.Persona, clock.GetUtcNow()).Templates.ToList();
        var items = await CatalogListing.DescribeResourcesAsync(manifests, templates, "uriTemplate", r => r.UriTemplate!, context);
        return CatalogListing.Result(context, "resourceTemplates", items, options.Value.ListResultTtl);
    }
}

/// <summary>
/// Shared pieces of the catalog-backed list methods.
/// </summary>
public static class CatalogListing
{
    /// <summary>
    /// Builds a list result with caching hints for modern callers (always <c>private</c>: lists are filtered per agent
    /// and persona).
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <param name="field">Result field.</param>
    /// <param name="items">Items.</param>
    /// <param name="ttl">Freshness hint.</param>
    /// <returns>The response.</returns>
    public static JsonRpcResponse Result(GatewayContext context, string field, JsonNode?[] items, TimeSpan ttl)
    {
        var result = new JsonObject { [field] = new JsonArray(items) };
        CacheHints.Apply(result, context.IsStateless, ttl);
        return JsonRpcResponse.Success(context.Request.Id, result);
    }

    /// <summary>
    /// Describes granted resources or templates that are not withheld by manifest verification.
    /// </summary>
    /// <param name="manifests">Manifest verifier.</param>
    /// <param name="resources">Granted entries.</param>
    /// <param name="addressField">Descriptor field for the address (<c>uri</c> or <c>uriTemplate</c>).</param>
    /// <param name="address">Address selector.</param>
    /// <param name="context">Request context.</param>
    /// <returns>Descriptors.</returns>
    public static async Task<JsonNode?[]> DescribeResourcesAsync(
        ManifestVerifier manifests,
        IReadOnlyList<Granted<CatalogResourceDto>> resources,
        string addressField,
        Func<CatalogResourceDto, string> address,
        GatewayContext context)
    {
        var withheld = await manifests.WithheldByServerAsync(resources.Select(r => r.Server), CapabilityKinds.Resource, context.Http.RequestAborted);
        return resources
            .Where(r => !withheld[r.Server.Key].Contains(r.Entry.Name))
            .Select(r =>
            {
                var descriptor = new JsonObject { [addressField] = address(r.Entry), ["name"] = r.Entry.Name };
                if (r.Entry.Description is { } description) descriptor["description"] = description;
                if (r.Entry.MimeType is { } mimeType) descriptor["mimeType"] = mimeType;
                return (JsonNode?)descriptor;
            })
            .ToArray();
    }
}
