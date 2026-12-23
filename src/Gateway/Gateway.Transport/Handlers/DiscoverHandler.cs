using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Protocol;
using Microsoft.Extensions.Options;

namespace Gateway.Transport.Handlers;

/// <summary>
/// <c>server/discover</c> (MCP 2026-07-28): the gateway's supported protocol versions (both eras), capabilities and
/// guidance. Like every MCP request it is authenticated and the agent must be registered and active; the gateway's
/// identity is added to <c>_meta</c> by the result shaper.
/// </summary>
/// <param name="options">Gateway options.</param>
public sealed class DiscoverHandler(IOptions<GatewayOptions> options) : IMcpMethodHandler
{
    /// <summary>Method name.</summary>
    public const string MethodName = "server/discover";

    /// <summary>Guidance for the agent's model, shared with <c>initialize</c>.</summary>
    public const string Instructions = "Tools are filtered to this agent's access contract. Every call is authorized, inspected and audited.";

    /// <inheritdoc />
    public string Method => MethodName;

    /// <inheritdoc />
    public ProtocolEras Eras => ProtocolEras.Modern;

    /// <inheritdoc />
    public Task<JsonRpcResponse?> HandleAsync(GatewayContext context)
    {
        var settings = options.Value;
        var result = new JsonObject
        {
            ["supportedVersions"] = new JsonArray(settings.SupportedProtocolVersions.Select(v => (JsonNode?)v).ToArray()),
            ["capabilities"] = Capabilities(),
            ["instructions"] = Instructions,
        };
        CacheHints.Apply(result, context.IsStateless, settings.ListResultTtl);
        return Task.FromResult<JsonRpcResponse?>(JsonRpcResponse.Success(context.Request.Id, result));
    }

    /// <summary>
    /// The gateway's capabilities: tools, prompts and resources, with list-change notifications delivered over
    /// <c>subscriptions/listen</c> on modern revisions (legacy sessions have no stream to receive them). Per-resource
    /// update subscriptions are not offered.
    /// </summary>
    /// <param name="listChanged">Whether list-change notifications are offered.</param>
    /// <returns>The capabilities object.</returns>
    public static JsonObject Capabilities(bool listChanged = true) => new()
    {
        ["tools"] = new JsonObject { ["listChanged"] = listChanged },
        ["prompts"] = new JsonObject { ["listChanged"] = listChanged },
        ["resources"] = new JsonObject { ["subscribe"] = false, ["listChanged"] = listChanged },
    };
}
