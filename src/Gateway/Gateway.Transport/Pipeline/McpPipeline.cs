using Gateway.Core;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;

namespace Gateway.Transport.Pipeline;

/// <summary>
/// Composes the registered <see cref="IGatewayStage"/>s (ordered by <see cref="IGatewayStage.Order"/>) around the method
/// dispatcher. The chain is built once; each request flows through every stage in order and the response flows back.
/// </summary>
public sealed class McpPipeline
{
    private readonly GatewayDelegate _entry;

    /// <summary>
    /// Builds the pipeline.
    /// </summary>
    /// <param name="stages">Registered stages.</param>
    /// <param name="methods">Method registry.</param>
    public McpPipeline(IEnumerable<IGatewayStage> stages, McpMethodRegistry methods)
    {
        GatewayDelegate pipeline = context => DispatchAsync(context, methods);
        foreach (var stage in stages.OrderByDescending(s => s.Order))
        {
            var next = pipeline;
            var spanName = $"gateway.{stage.GetType().Name}";
            pipeline = async context =>
            {
                using var activity = GatewayTelemetry.Source.StartActivity(spanName);
                return await stage.InvokeAsync(context, next);
            };
        }

        _entry = pipeline;
    }

    /// <summary>
    /// Runs a request through the pipeline.
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <returns>The response, or <c>null</c> for notifications.</returns>
    public Task<JsonRpcResponse?> InvokeAsync(GatewayContext context) => _entry(context);

    /// <summary>
    /// Terminal step: invokes the method's handler, or answers "Method not found" when the method does not exist in the
    /// request's protocol era.
    /// </summary>
    private static Task<JsonRpcResponse?> DispatchAsync(GatewayContext context, McpMethodRegistry methods) =>
        methods.Find(context.Request.Method) is { } handler && handler.Eras.HasFlag(context.IsStateless ? ProtocolEras.Modern : ProtocolEras.Legacy)
            ? handler.HandleAsync(context)
            : Task.FromResult<JsonRpcResponse?>(context.Request.IsNotification
                ? null
                : JsonRpcResponse.Failure(context.Request.Id, new JsonRpcError(JsonRpcConstants.MethodNotFound, "Method not found.", new System.Text.Json.Nodes.JsonObject { ["reason"] = Gateway.Core.Errors.GatewayReasons.MethodUnknown })));
}
