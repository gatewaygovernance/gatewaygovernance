using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Protocol;
using Microsoft.Extensions.Options;
using Platform.Security.Mcp;

namespace Gateway.Transport.Protocol;

/// <summary>
/// Protocol era detection and modern request validation (MCP 2026-07-28). A request is modern when its body carries
/// <c>_meta.io.modelcontextprotocol/protocolVersion</c> or its <c>MCP-Protocol-Version</c> header names a modern
/// revision; it is then served statelessly and must pass, in order:
/// <list type="number">
/// <item><c>MCP-Protocol-Version</c> present and equal to the body version, else <c>HeaderMismatch</c> (400).</item>
/// <item>The required <c>_meta</c> fields (version, client capabilities), else <c>Invalid params</c> (400).</item>
/// <item>A supported version, else <c>UnsupportedProtocolVersion</c> (400) listing the supported versions.</item>
/// <item><c>Mcp-Method</c> and, where required, <c>Mcp-Name</c> equal to the body, else <c>HeaderMismatch</c> (400).</item>
/// </list>
/// Header and body must agree because intermediaries route and enforce on the headers while servers act on the body.
/// <c>Mcp-Param-*</c> headers are checked once the tool is known (schema validation stage). Legacy requests
/// pass through to session binding unchanged.
/// </summary>
/// <param name="options">Gateway options (supported versions).</param>
public sealed class RequestMetadataStage(IOptions<GatewayOptions> options) : IGatewayStage
{
    /// <inheritdoc />
    public int Order => StageOrder.Protocol;

    /// <inheritdoc />
    public Task<JsonRpcResponse?> InvokeAsync(GatewayContext context, GatewayDelegate next)
    {
        var request = context.Request;
        var headerVersion = context.Http.Request.Headers[McpHeaders.ProtocolVersion].ToString();
        if (!RequestMetadata.HasVersionField(request.Params) && !ProtocolVersions.IsModern(headerVersion))
        {
            return next(context);
        }

        var bodyVersion = RequestMetadata.DeclaredVersion(request.Params);
        if (string.IsNullOrEmpty(headerVersion) || headerVersion != bodyVersion)
        {
            throw GatewayRejection.HeaderMismatch($"{McpHeaders.ProtocolVersion} must be present and equal the request's _meta protocol version.");
        }

        if (!RequestMetadata.TryParse(request.Params, out var metadata))
        {
            throw new GatewayRejection(400, JsonRpcConstants.InvalidParams, GatewayReasons.RequestMetadataInvalid,
                "The request's _meta must carry io.modelcontextprotocol/protocolVersion and io.modelcontextprotocol/clientCapabilities.");
        }

        var supported = options.Value.SupportedProtocolVersions;
        if (!ProtocolVersions.IsModern(metadata!.ProtocolVersion) || !supported.Contains(metadata.ProtocolVersion))
        {
            throw new GatewayRejection(400, GatewayErrorCodes.UnsupportedProtocolVersion, GatewayReasons.ProtocolVersionUnsupported, "Unsupported protocol version.")
            {
                ErrorData = new JsonObject
                {
                    ["supported"] = new JsonArray(supported.Select(v => (JsonNode?)v).ToArray()),
                    ["requested"] = metadata.ProtocolVersion,
                },
            };
        }

        CheckStandardHeaders(context);
        context.Metadata = metadata;
        context.ProtocolVersion = metadata.ProtocolVersion;
        return next(context);
    }

    /// <summary>
    /// Checks <c>Mcp-Method</c> and, for named requests, <c>Mcp-Name</c> against the body.
    /// </summary>
    private static void CheckStandardHeaders(GatewayContext context)
    {
        var headers = context.Http.Request.Headers;
        if (headers[McpHeaders.Method].ToString() != context.Request.Method)
        {
            throw GatewayRejection.HeaderMismatch($"{McpHeaders.Method} must be present and equal the request method.");
        }

        var nameField = context.Request.Method switch
        {
            "tools/call" or "prompts/get" => "name",
            "resources/read" => "uri",
            _ => null,
        };
        if (nameField is null) return;

        var bodyName = context.Request.Params?[nameField] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        if (!McpHeaderValues.TryDecode(headers[McpHeaders.Name].ToString(), out var headerName) || headerName.Length == 0 || headerName != bodyName)
        {
            throw GatewayRejection.HeaderMismatch($"{McpHeaders.Name} must be present and equal params.{nameField}.");
        }
    }
}
