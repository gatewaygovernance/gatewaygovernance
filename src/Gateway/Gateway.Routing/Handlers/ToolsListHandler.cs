using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.Controls;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Protocol;
using Gateway.Policy.Authorization;
using Gateway.Routing.Manifests;
using Gateway.Routing.Schemas;
using Microsoft.Extensions.Options;
using Platform.Controls;
using Platform.Policy;

namespace Gateway.Routing.Handlers;

/// <summary>
/// <c>tools/list</c>: returns the agent's view of tools (MG-F02) from the registry's pinned catalog, not from live
/// backends, so a connector restart cannot change what the agent sees (MG-F07) and descriptions are the screened ones.
/// Tools a server no longer advertises as pinned (rug-pull verdicts) are withheld.
/// </summary>
/// <param name="manifests">Manifest verifier.</param>
/// <param name="options">Gateway options (list caching).</param>
/// <param name="controls">The gateway's controls (contract-authorization mode and shadow periods).</param>
/// <param name="clock">Time source.</param>
public sealed class ToolsListHandler(ManifestVerifier manifests, IOptions<GatewayOptions> options, IControls controls, TimeProvider clock) : IMcpMethodHandler
{
    /// <inheritdoc />
    public string Method => "tools/list";

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> HandleAsync(GatewayContext context)
    {
        var now = clock.GetUtcNow();
        var view = new ToolView(context.RequiredPolicy, context.Subject?.Persona, now);
        var shadow = ShadowMode.IsActive(context, controls, GatewayControls.ContractAuthorization, now);
        var servers = shadow ? context.RequiredPolicy.Servers : view.Tools.Select(t => t.Server).DistinctBy(s => s.Key);
        var withheld = await manifests.WithheldByServerAsync(servers, CapabilityKinds.Tool, context.Http.RequestAborted);

        var visible = view.Tools.Where(t => !withheld[t.Server.Key].Contains(t.Tool.Name)).Select(t => (Name: t.ExposedName, Server: t.Server, Tool: t.Tool)).ToList();
        if (shadow)
        {
            // Shadow mode: also list the tools the contract does not grant yet (ShadowTools), so the pilot agent keeps
            // working. Manifest pinning still applies.
            visible.AddRange(ShadowTools.For(context.RequiredPolicy, context.Subject, now)
                .Where(t => !withheld[t.Server.Key].Contains(t.Tool.Name) && visible.All(v => v.Name != t.ExposedName))
                .Select(t => (Name: t.ExposedName, t.Server, t.Tool)));
        }

        var tools = new JsonArray(visible.OrderBy(t => t.Name, StringComparer.Ordinal).Select(t => (JsonNode?)Describe(t.Name, t.Tool, context.IsStateless)).ToArray());
        var result = new JsonObject { ["tools"] = tools };
        CacheHints.Apply(result, context.IsStateless, options.Value.ListResultTtl);
        return JsonRpcResponse.Success(context.Request.Id, result);
    }

    /// <summary>
    /// Builds the MCP tool descriptor (output schemas are adapted for legacy agents, see <see cref="LegacyOutputShape"/>).
    /// </summary>
    private static JsonObject Describe(string exposedName, CatalogToolDto tool, bool stateless)
    {
        var descriptor = new JsonObject
        {
            ["name"] = exposedName,
            ["description"] = tool.Description,
            ["inputSchema"] = JsonNode.Parse(tool.InputSchema),
        };
        if (tool.OutputSchema is { } output) descriptor["outputSchema"] = stateless ? JsonNode.Parse(output) : LegacyOutputShape.Schema(output);
        return descriptor;
    }
}
