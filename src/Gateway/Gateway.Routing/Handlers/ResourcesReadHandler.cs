using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Policy;
using Gateway.Core.Protocol;
using Gateway.Inspection;
using Gateway.Policy.Authorization;
using Gateway.Routing.Backend;
using Platform.Policy;

namespace Gateway.Routing.Handlers;

/// <summary>
/// <c>resources/read</c>: the URI must be covered by exactly one granted resource
/// (<see cref="PromptAndResourceAuthorizationStage"/>) and the server must still advertise that resource as pinned.
/// Everything the server returns must stay inside the resource that was read: a content item whose URI the authorized
/// entry does not cover fails the read (<c>resource_scope_violation</c>) rather than leaking another document. The
/// result is rebuilt from its defined fields (<see cref="ResultAllowlist"/>); URIs, text and text blobs are inspected,
/// and binary contents are counted as uninspected, as for tool results. Results are never cached
/// by clients across callers (<c>cacheScope: private</c>, immediately stale).
/// </summary>
/// <param name="runner">Shared proxy path.</param>
/// <param name="inspector">Response-path inspector.</param>
public sealed class ResourcesReadHandler(ProxiedRequestRunner runner, ResultInspector inspector) : IMcpMethodHandler
{
    /// <inheritdoc />
    public string Method => PromptAndResourceAuthorizationStage.ResourcesRead;

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> HandleAsync(GatewayContext context)
    {
        var capability = ResolvedCapability.Required(context);
        var resource = (CatalogResourceDto)capability.Entry;
        var uri = context.Request.Params!["uri"]!.GetValue<string>();
        var outcome = await runner.RunAsync(context, capability, new JsonObject { ["uri"] = uri }, uri, []);
        if (outcome.Response is not null) return outcome.Response;

        var contents = (outcome.Result!["contents"] as JsonArray ?? []).ToList();
        if (contents.Any(c => c is not JsonObject item || item["uri"] is not JsonValue v || !v.TryGetValue<string>(out var contentUri) || !ResourceView.Covers(resource, contentUri)))
        {
            throw BackendTransport.Failure(capability.Server, "returned contents outside the resource that was read", GatewayReasons.ResourceScopeViolation);
        }

        var result = ResultAllowlist.Resource(outcome.Result!);
        await inspector.InspectAsync(context, capability.ExposedName, resource.InspectionMode, capability.GrantedDataClasses, ResultSegments.ForResource(result));
        CacheHints.Apply(result, context.IsStateless, TimeSpan.Zero);
        return JsonRpcResponse.Success(context.Request.Id, result);
    }
}
