using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Protocol;
using Microsoft.Extensions.Options;

namespace Gateway.Transport.Protocol;

/// <summary>
/// Shapes successful results for the caller's protocol era, whatever era the backend spoke:
/// <list type="bullet">
/// <item>Modern: every result carries <c>resultType</c> (<c>complete</c> unless a handler set another) and identifies
/// the gateway in <c>_meta.io.modelcontextprotocol/serverInfo</c>.</item>
/// <item>Legacy: modern-only fields are removed.</item>
/// </list>
/// Backends never identify themselves to agents: the agent's server is the gateway.
/// </summary>
/// <param name="options">Gateway options (server identity).</param>
public sealed class ResultShaper(IOptions<GatewayOptions> options)
{
    /// <summary>Result type of an ordinary, final result.</summary>
    public const string Complete = "complete";

    private static readonly string[] ModernOnlyFields = ["resultType", "ttlMs", "cacheScope"];

    /// <summary>
    /// Returns the response with its result shaped for the request's era (errors are returned unchanged).
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <param name="response">Response from the pipeline.</param>
    /// <returns>The shaped response.</returns>
    public JsonRpcResponse Shape(GatewayContext context, JsonRpcResponse response)
    {
        if (response.Error is not null || response.Result is not JsonObject original) return response;

        var result = (JsonObject)original.DeepClone();
        var meta = result[MetaKeys.Meta] as JsonObject;
        meta?.Remove(MetaKeys.ServerInfo);

        if (context.IsStateless)
        {
            result["resultType"] ??= Complete;
            if (meta is null)
            {
                meta = new JsonObject();
                result[MetaKeys.Meta] = meta;
            }

            meta[MetaKeys.ServerInfo] = new JsonObject { ["name"] = options.Value.ServerName, ["version"] = options.Value.ServerVersion };
        }
        else
        {
            foreach (var field in ModernOnlyFields) result.Remove(field);
            if (meta is { Count: 0 }) result.Remove(MetaKeys.Meta);
        }

        return response with { Result = result };
    }
}
