using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.Protocol;
using Platform.Security.Mcp;

namespace Gateway.Routing.Backend;

/// <summary>
/// Builds requests to modern (stateless) backends: the per-request <c>_meta</c> fields and the mirrored headers that
/// MCP 2026-07-28 requires on every POST (<c>MCP-Protocol-Version</c>, <c>Mcp-Method</c>, <c>Mcp-Name</c> and the
/// tool's <c>Mcp-Param-*</c> headers). The gateway identifies itself as the client; the agent's own client identity is
/// never forwarded.
/// </summary>
public static class ModernRequest
{
    /// <summary>
    /// Returns a copy of the parameters with the gateway's request metadata.
    /// </summary>
    /// <param name="parameters">Method parameters (any client-supplied <c>_meta</c> is replaced, except the gateway's own <c>progressToken</c>).</param>
    /// <param name="version">Protocol version.</param>
    /// <param name="clientCapabilities">Capabilities declared for this request.</param>
    /// <param name="options">Gateway options (client identity).</param>
    /// <returns>The parameters to send.</returns>
    public static JsonObject Parameters(JsonObject parameters, string version, JsonObject clientCapabilities, GatewayOptions options)
    {
        var copy = (JsonObject)parameters.DeepClone();
        var progressToken = copy[MetaKeys.Meta]?["progressToken"]?.DeepClone();
        copy[MetaKeys.Meta] = new JsonObject
        {
            [MetaKeys.ProtocolVersion] = version,
            [MetaKeys.ClientInfo] = new JsonObject { ["name"] = options.ServerName, ["version"] = options.ServerVersion },
            [MetaKeys.ClientCapabilities] = clientCapabilities.DeepClone(),
        };
        if (progressToken is not null) copy[MetaKeys.Meta]!["progressToken"] = progressToken;
        return copy;
    }

    /// <summary>
    /// The mirrored request headers.
    /// </summary>
    /// <param name="version">Protocol version.</param>
    /// <param name="method">JSON-RPC method.</param>
    /// <param name="name">Value of <c>params.name</c> / <c>params.uri</c> for named requests, else <c>null</c>.</param>
    /// <param name="paramHeaders">Tool parameters mirrored into headers, with the call's arguments.</param>
    /// <param name="arguments">Tool arguments.</param>
    /// <returns>Header names and values.</returns>
    public static Dictionary<string, string> Headers(string version, string method, string? name = null, IReadOnlyList<McpParamHeader>? paramHeaders = null, JsonNode? arguments = null)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["MCP-Protocol-Version"] = version,
            ["Mcp-Method"] = method,
        };
        if (name is not null) headers["Mcp-Name"] = McpHeaderValues.Encode(name);
        foreach (var header in paramHeaders ?? [])
        {
            if (header.ValueIn(arguments) is { } value) headers[header.HeaderName] = McpHeaderValues.Encode(value);
        }

        return headers;
    }
}
