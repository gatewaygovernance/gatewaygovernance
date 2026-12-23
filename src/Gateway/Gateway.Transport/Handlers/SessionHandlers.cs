using System.Text.Json.Nodes;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Sessions;
using Gateway.Transport.Pipeline;

namespace Gateway.Transport.Handlers;

/// <summary>
/// <c>notifications/initialized</c> (legacy revisions): acknowledged with HTTP 202 and no body.
/// </summary>
public sealed class InitializedNotificationHandler : IMcpMethodHandler
{
    /// <inheritdoc />
    public string Method => "notifications/initialized";

    /// <inheritdoc />
    public ProtocolEras Eras => ProtocolEras.Legacy;

    /// <inheritdoc />
    public Task<JsonRpcResponse?> HandleAsync(GatewayContext context) => Task.FromResult<JsonRpcResponse?>(null);
}

/// <summary>
/// <c>ping</c>: liveness check within a legacy session (removed in 2026-07-28).
/// </summary>
public sealed class PingHandler : IMcpMethodHandler
{
    /// <inheritdoc />
    public string Method => "ping";

    /// <inheritdoc />
    public ProtocolEras Eras => ProtocolEras.Legacy;

    /// <inheritdoc />
    public Task<JsonRpcResponse?> HandleAsync(GatewayContext context) =>
        Task.FromResult<JsonRpcResponse?>(context.Request.IsNotification ? null : JsonRpcResponse.Success(context.Request.Id, new JsonObject()));
}

/// <summary>
/// Internal handler behind <c>DELETE /mcp</c>: terminates the caller's own session (binding already checked).
/// </summary>
/// <param name="store">Session store.</param>
public sealed class SessionTerminateHandler(ISessionStore store) : IMcpMethodHandler
{
    /// <summary>Internal pseudo-method name.</summary>
    public const string MethodName = McpMethodRegistry.InternalPrefix + "session-terminate";

    /// <inheritdoc />
    public string Method => MethodName;

    /// <inheritdoc />
    public ProtocolEras Eras => ProtocolEras.Legacy;

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> HandleAsync(GatewayContext context)
    {
        if (context.Session is { } session)
        {
            await store.DeleteAsync(session.IdHash, context.Http.RequestAborted);
        }

        return null;
    }
}
