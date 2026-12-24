using Gateway.Core;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Sessions;
using Gateway.Transport.Handlers;
using Gateway.Transport.Pipeline;
using Microsoft.Extensions.Options;

namespace Gateway.Transport.Sessions;

/// <summary>
/// Session binding (session-binding) for legacy protocol revisions: after <c>initialize</c>, every request must present a live
/// session that was created by the same agent principal and issuer, in this environment, with the negotiated protocol
/// version. A session can never be reused by another agent or across environments. Modern (stateless) requests have no
/// session: each is authenticated and authorized on its own, and any <c>Mcp-Session-Id</c> header they carry is ignored.
/// Activity extends the idle lifetime, except on the request that terminates the session (it is never saved back).
/// </summary>
/// <param name="store">Session store.</param>
/// <param name="methods">Method registry (which methods may run without a session).</param>
/// <param name="options">Gateway options.</param>
/// <param name="clock">Time source.</param>
public sealed class SessionStage(ISessionStore store, McpMethodRegistry methods, IOptions<GatewayOptions> options, TimeProvider clock) : IGatewayStage
{
    private static readonly TimeSpan TouchInterval = TimeSpan.FromSeconds(60);

    /// <inheritdoc />
    public int Order => StageOrder.Session;

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> InvokeAsync(GatewayContext context, GatewayDelegate next)
    {
        if (context.IsStateless || methods.AllowsMissingSession(context.Request.Method)) return await next(context);

        var session = await LoadBoundSessionAsync(context);
        context.Session = session;
        context.ProtocolVersion = session.ProtocolVersion;

        var response = await next(context);
        if (context.Request.Method == SessionTerminateHandler.MethodName) return response;

        var now = clock.GetUtcNow();
        if (now - session.LastSeenAt > TouchInterval)
        {
            session.LastSeenAt = now;
            await store.SaveAsync(session, context.Http.RequestAborted);
        }

        return response;
    }

    /// <summary>
    /// Loads the session named by the request header and checks liveness, binding and protocol version.
    /// </summary>
    private async Task<GatewaySession> LoadBoundSessionAsync(GatewayContext context)
    {
        var headers = context.Http.Request.Headers;
        var sessionId = headers[McpHeaders.SessionId].ToString();
        if (string.IsNullOrEmpty(sessionId))
        {
            throw new GatewayRejection(400, GatewayErrorCodes.SessionInvalid, GatewayReasons.SessionRequired, "An Mcp-Session-Id header is required.");
        }

        var session = await store.FindAsync(SessionIds.Hash(sessionId), context.Http.RequestAborted);
        var now = clock.GetUtcNow();
        if (session is null || !SessionLifetime.IsAlive(session, options.Value, now))
        {
            throw new GatewayRejection(404, GatewayErrorCodes.SessionInvalid, GatewayReasons.SessionUnknown, "The session does not exist or has expired; re-initialize.");
        }

        var actor = context.RequiredActor;
        if (session.ActorPrincipal != actor.Subject || session.ActorIssuer != actor.Issuer || session.Environment != options.Value.Environment)
        {
            throw new GatewayRejection(403, GatewayErrorCodes.SessionInvalid, GatewayReasons.SessionMismatch, "The session belongs to a different agent identity or environment.");
        }

        if (headers[McpHeaders.ProtocolVersion].ToString() != session.ProtocolVersion)
        {
            throw new GatewayRejection(400, GatewayErrorCodes.SessionInvalid, GatewayReasons.ProtocolVersionUnsupported, "MCP-Protocol-Version must match the negotiated version.");
        }

        return session;
    }
}
