using System.Text.Json.Nodes;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Policy;
using Gateway.Policy.Authorization;
using Platform.Policy;

namespace Gateway.Routing.Schemas;

/// <summary>
/// Validates arguments against the registered declaration before anything is forwarded (MG-F05): <c>tools/call</c>
/// against the tool's input schema, <c>prompts/get</c> against the prompt's declared arguments. An invalid call returns
/// a structured <c>invalid params</c> error listing locations, never values. On modern revisions a tool's
/// <c>Mcp-Param-*</c> headers must first match the arguments (<c>HeaderMismatch</c>).
/// </summary>
/// <param name="validator">Schema validator.</param>
/// <param name="paramHeaders">The tools' mirrored parameter headers.</param>
public sealed class SchemaValidationStage(ToolSchemaValidator validator, ToolParamHeaders paramHeaders) : IGatewayStage
{
    /// <inheritdoc />
    public int Order => StageOrder.SchemaValidation;

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> InvokeAsync(GatewayContext context, GatewayDelegate next)
    {
        var arguments = context.Request.Params?["arguments"];
        IReadOnlyList<string> errors;
        switch (context.Request.Method)
        {
            case ToolAuthorizationStage.ToolsCall:
                var tool = ToolAuthorizationStage.RequiredTool(context);
                if (context.IsStateless && paramHeaders.FindMismatch(tool.Tool, context.Http.Request.Headers, arguments) is { } header)
                {
                    throw GatewayRejection.HeaderMismatch($"{header} must match the corresponding tool argument.");
                }

                errors = validator.ValidateArguments(tool.Tool, arguments);
                break;
            case PromptAndResourceAuthorizationStage.PromptsGet:
                errors = validator.ValidatePromptArguments((CatalogPromptDto)ResolvedCapability.Required(context).Entry, arguments);
                break;
            default:
                return await next(context);
        }

        if (errors.Count == 0) return await next(context);

        return JsonRpcResponse.Failure(
            context.Request.Id,
            new JsonRpcError(
                JsonRpcConstants.InvalidParams,
                "The arguments do not match the registered declaration.",
                new JsonObject
                {
                    ["reason"] = GatewayReasons.SchemaViolation,
                    ["traceId"] = context.TraceId,
                    ["errors"] = new JsonArray(errors.Select(e => (JsonNode?)e).ToArray()),
                }));
    }
}
