using System.Text.Json.Nodes;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Policy;
using Gateway.Inspection;
using Gateway.Policy.Authorization;
using Gateway.Routing.Schemas;

namespace Gateway.Routing.Handlers;

/// <summary>
/// <c>tools/call</c>: forwards an authorized call (resolved by <see cref="ToolAuthorizationStage"/>) through the shared
/// proxy path (<see cref="ProxiedRequestRunner"/>: manifest pinning, multi round-trip requests, error relay), rebuilds
/// the result from its defined fields (<see cref="ResultAllowlist"/>), validates a structured result against the
/// registered output schema (MG-F05), then inspects the result before it reaches the agent (result-inspection).
/// </summary>
/// <param name="runner">Shared proxy path.</param>
/// <param name="schemas">Schema validator.</param>
/// <param name="paramHeaders">The tools' mirrored parameter headers.</param>
/// <param name="inspector">Response-path inspector.</param>
public sealed class ToolsCallHandler(ProxiedRequestRunner runner, ToolSchemaValidator schemas, ToolParamHeaders paramHeaders, ResultInspector inspector) : IMcpMethodHandler
{
    /// <summary>Longest progress message relayed, in characters.</summary>
    public const int MaxProgressMessage = 1024;

    /// <inheritdoc />
    public string Method => ToolAuthorizationStage.ToolsCall;


    /// <inheritdoc />
    public async Task<JsonRpcResponse?> HandleAsync(GatewayContext context)
    {
        var tool = ToolAuthorizationStage.RequiredTool(context);
        var capability = ResolvedCapability.Required(context);
        var parameters = new JsonObject { ["name"] = tool.Tool.Name, ["arguments"] = context.Request.Params?["arguments"]?.DeepClone() ?? new JsonObject() };
        Func<JsonObject, Task>? onProgress = null;
        if (context.Progress is { } relay)
        {
            var token = Guid.NewGuid().ToString("N");
            parameters["_meta"] = new JsonObject { ["progressToken"] = token };
            onProgress = notification => RelayAsync(context, tool, capability, relay, token, notification);
        }

        var outcome = await runner.RunAsync(context, capability, parameters, tool.Tool.Name, paramHeaders.For(tool.Tool), onProgress);
        if (outcome.Response is not null) return outcome.Response;

        var result = ResultAllowlist.Tool(outcome.Result!);
        if (schemas.ValidateResult(tool.Tool, result).Count > 0)
        {
            throw new GatewayRejection(502, GatewayErrorCodes.BackendError, GatewayReasons.SchemaViolation, "The tool returned a result that does not match its registered output schema.");
        }

        await inspector.InspectAsync(context, tool.ExposedName, tool.Tool.InspectionMode, capability.GrantedDataClasses, ResultSegments.ForTool(result));
        if (!context.IsStateless) LegacyOutputShape.WrapResult(result, tool.Tool.OutputSchema);
        return JsonRpcResponse.Success(context.Request.Id, result);
    }

    /// <summary>
    /// Relays one backend progress notification for this call to the agent (MS-N07). The server's message is server
    /// output, so it is inspected like a result: a redacted message is relayed redacted, and a message that inspection
    /// withholds (or cannot inspect) is dropped while the progress numbers still go through. Messages are truncated to
    /// <see cref="MaxProgressMessage"/> characters. Once the relay's limit is reached, notifications are dropped
    /// without being inspected.
    /// </summary>
    private async Task RelayAsync(GatewayContext context, ExposedTool tool, ResolvedCapability capability, IProgressRelay relay, string token, JsonObject notification)
    {
        if (relay.Exhausted || notification["params"] is not JsonObject progress || progress["progressToken"]?.ToString() != token) return;
        if (progress["progress"] is not JsonValue value || !value.TryGetValue<double>(out _)) return;

        var message = progress["message"] is JsonValue text && text.TryGetValue<string>(out var raw) ? raw[..Math.Min(raw.Length, MaxProgressMessage)] : null;
        if (message is not null)
        {
            var holder = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = message }) };
            try
            {
                await inspector.InspectAsync(context, tool.ExposedName, tool.Tool.InspectionMode, capability.GrantedDataClasses, ResultSegments.ForTool(holder));
                message = holder["content"]?[0]?["text"]?.GetValue<string>();
            }
            catch (GatewayRejection)
            {
                message = null;
            }
        }

        var total = progress["total"] is JsonValue totalValue && totalValue.TryGetValue<double>(out _) ? totalValue : null;
        await relay.SendAsync(value, total, message);
    }
}
