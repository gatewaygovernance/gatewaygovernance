using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Protocol;
using Gateway.Core.Sessions;
using Gateway.Transport.Sessions;
using Microsoft.Extensions.Options;

namespace Gateway.Transport.Handlers;

/// <summary>
/// <c>initialize</c> (legacy revisions only): negotiates a legacy protocol revision, creates a session bound to the
/// validated agent identity and environment, and advertises the governed capabilities (tools, prompts, resources). A client asking for a modern revision here is offered the newest legacy one; modern clients
/// skip the handshake entirely.
/// </summary>
/// <param name="store">Session store.</param>
/// <param name="options">Gateway options.</param>
/// <param name="clock">Time source.</param>
public sealed class InitializeHandler(ISessionStore store, IOptions<GatewayOptions> options, TimeProvider clock) : IMcpMethodHandler
{
    /// <inheritdoc />
    public string Method => "initialize";

    /// <inheritdoc />
    public bool AllowsMissingSession => true;

    /// <inheritdoc />
    public ProtocolEras Eras => ProtocolEras.Legacy;

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> HandleAsync(GatewayContext context)
    {
        var settings = options.Value;
        var requested = context.Request.Params?["protocolVersion"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        var legacy = ProtocolVersions.Legacy(settings.SupportedProtocolVersions);
        var negotiated = requested is not null && legacy.Contains(requested) ? requested : legacy[0];

        var sessionId = SessionIds.Create();
        var now = clock.GetUtcNow();
        var actor = context.RequiredActor;
        var session = new GatewaySession
        {
            IdHash = SessionIds.Hash(sessionId),
            ActorPrincipal = actor.Subject,
            ActorIssuer = actor.Issuer,
            Environment = settings.Environment,
            ProtocolVersion = negotiated,
            CreatedAt = now,
            LastSeenAt = now,
        };
        await store.SaveAsync(session, context.Http.RequestAborted);

        context.Session = session;
        context.ProtocolVersion = negotiated;
        context.Http.Response.Headers[McpHeaders.SessionId] = sessionId;

        return JsonRpcResponse.Success(context.Request.Id, new JsonObject
        {
            ["protocolVersion"] = negotiated,
            ["capabilities"] = DiscoverHandler.Capabilities(listChanged: false),
            ["serverInfo"] = new JsonObject { ["name"] = settings.ServerName, ["version"] = settings.ServerVersion },
            ["instructions"] = DiscoverHandler.Instructions,
        });
    }
}
