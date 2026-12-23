using System.Net;
using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.Errors;
using Gateway.Core.Pipeline;
using Gateway.Core.Sessions;
using Microsoft.Extensions.Options;
using Platform.Security.Hashing;
using Platform.Security.Mcp;
using Platform.Policy;

namespace Gateway.Routing.Backend;

/// <summary>
/// The gateway's MCP client toward backend servers, in whichever protocol era each backend speaks
/// (<see cref="BackendProtocolSelector"/>), independently of the agent's era:
/// <list type="bullet">
/// <item>Modern backends are called statelessly with the gateway's request metadata and mirrored headers; a backend
/// that rejects the version is probed again and the call retried once (it was not executed).</item>
/// <item>Legacy backends get one backend session per agent session, server and subject, re-initialized once if the
/// backend forgot it. A modern (sessionless) agent gets a backend session scope per agent and subject, so a stateful
/// backend never mixes two agents' or two users' state.</item>
/// </list>
/// Every request is for one capability (tool, prompt or resource), whose minimum scope the credential forwarding uses
/// (<see cref="BackendTransport"/>).
/// </summary>
/// <param name="transport">Backend transport.</param>
/// <param name="protocols">Backend protocol selection.</param>
/// <param name="sessions">Session store (backend sessions of legacy backends).</param>
/// <param name="gatewayOptions">Gateway options (client identity, session lifetimes).</param>
/// <param name="clock">Time source.</param>
public sealed class McpBackendClient(
    BackendTransport transport,
    BackendProtocolSelector protocols,
    ISessionStore sessions,
    IOptions<GatewayOptions> gatewayOptions,
    TimeProvider clock)
{
    /// <summary>Named HTTP client used for backend calls.</summary>
    public const string ClientName = BackendTransport.ClientName;

    /// <summary>Most pages read when listing a server's capabilities for manifest verification.</summary>
    private const int MaxListPages = 20;

    /// <summary>Context item caching the backend session scope of a modern agent for the request.</summary>
    private const string ScopeItem = "backend.session-scope";

    /// <summary>Multi round-trip fields that only modern backends understand.</summary>
    private static readonly string[] ModernOnlyParameters = ["inputResponses", "requestState"];

    /// <summary>
    /// Sends one request (<c>tools/call</c>, <c>prompts/get</c>, <c>resources/read</c>) and returns the backend's
    /// JSON-RPC response (result or error).
    /// </summary>
    /// <param name="server">Target server.</param>
    /// <param name="capability">Catalog capability the request is for.</param>
    /// <param name="method">JSON-RPC method.</param>
    /// <param name="parameters">Method parameters (server-side name or URI and, on a retry, multi round-trip fields).</param>
    /// <param name="mirroredName">Value of <c>Mcp-Name</c> (tool or prompt name, or resource URI).</param>
    /// <param name="paramHeaders">Tool parameters mirrored into <c>Mcp-Param-*</c> headers (tools only).</param>
    /// <param name="clientCapabilities">Client capabilities declared to a modern backend for this request.</param>
    /// <param name="context">Gateway request context.</param>
    /// <param name="onProgress">Receives progress notifications while the call runs, if given (MS-N07).</param>
    /// <returns>The backend response object.</returns>
    public async Task<JsonObject> CallAsync(
        CatalogServerDto server,
        ICatalogCapabilityDto capability,
        string method,
        JsonObject parameters,
        string mirroredName,
        IReadOnlyList<McpParamHeader> paramHeaders,
        JsonObject clientCapabilities,
        GatewayContext context,
        Func<JsonObject, Task>? onProgress = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            var protocol = await protocols.SelectAsync(server, capability, context);
            BackendReply reply;
            if (protocol.IsModern)
            {
                reply = await transport.SendAsync(
                    server,
                    method,
                    ModernRequest.Parameters(parameters, protocol.Version, clientCapabilities, gatewayOptions.Value),
                    ModernRequest.Headers(protocol.Version, method, mirroredName, paramHeaders, parameters["arguments"]),
                    capability,
                    context,
                    onProgress: onProgress);
                if (reply.ErrorCode == GatewayErrorCodes.UnsupportedProtocolVersion && attempt == 0)
                {
                    protocols.Forget(server);
                    continue;
                }
            }
            else
            {
                var session = await EnsureSessionAsync(server, protocol, capability, context);
                reply = await SendLegacyAsync(server, session, method, Without(parameters, ModernOnlyParameters), capability, context, onProgress);
                if (reply.Status == HttpStatusCode.NotFound && session.SessionId is not null && attempt == 0)
                {
                    await ForgetSessionAsync(server, context);
                    continue;
                }
            }

            return reply.Body ?? throw BackendTransport.Failure(server, $"returned HTTP {(int)reply.Status} without a response");
        }
    }

    /// <summary>
    /// Lists what a backend currently advertises for a list method (all pages), for manifest verification.
    /// </summary>
    /// <param name="server">Target server.</param>
    /// <param name="method">List method (<c>tools/list</c>, <c>prompts/list</c>, <c>resources/list</c>, <c>resources/templates/list</c>).</param>
    /// <param name="field">Result field holding the items (<c>tools</c>, <c>prompts</c>, <c>resources</c>, <c>resourceTemplates</c>).</param>
    /// <param name="capability">Capability whose use triggered the check (selects forwarding scope).</param>
    /// <param name="context">Gateway request context.</param>
    /// <returns>Advertised descriptors.</returns>
    public async Task<IReadOnlyList<JsonObject>> ListAsync(CatalogServerDto server, string method, string field, ICatalogCapabilityDto capability, GatewayContext context)
    {
        var protocol = await protocols.SelectAsync(server, capability, context);
        var items = new List<JsonObject>();
        string? cursor = null;
        for (var page = 0; page < MaxListPages; page++)
        {
            var parameters = cursor is null ? new JsonObject() : new JsonObject { ["cursor"] = cursor };
            var reply = protocol.IsModern
                ? await transport.SendAsync(
                    server,
                    method,
                    ModernRequest.Parameters(parameters, protocol.Version, new JsonObject(), gatewayOptions.Value),
                    ModernRequest.Headers(protocol.Version, method),
                    capability,
                    context)
                : await SendLegacyAsync(server, await EnsureSessionAsync(server, protocol, capability, context), method, parameters, capability, context);
            if (reply.Body?["result"] is not JsonObject result) throw BackendTransport.Failure(server, $"did not answer {method}");

            items.AddRange((result[field] as JsonArray ?? []).OfType<JsonObject>());
            cursor = result["nextCursor"]?.GetValue<string>();
            if (string.IsNullOrEmpty(cursor)) return items;
        }

        throw BackendTransport.Failure(server, $"returns too many pages for {method}");
    }

    /// <summary>
    /// Returns the legacy backend session for this agent session (or scope), initializing one if needed.
    /// </summary>
    private async Task<BackendSession> EnsureSessionAsync(CatalogServerDto server, BackendProtocol protocol, ICatalogCapabilityDto capability, GatewayContext context)
    {
        var agentSession = await AgentSessionAsync(context);
        var key = BackendSessionKey(server, context);
        if (agentSession.BackendSessions.TryGetValue(key, out var existing)) return existing;

        var settings = gatewayOptions.Value;
        var initialize = new JsonObject
        {
            ["protocolVersion"] = protocol.Version,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = settings.ServerName, ["version"] = settings.ServerVersion },
        };
        var reply = await transport.SendAsync(server, "initialize", initialize, new Dictionary<string, string>(), capability, context);
        if (reply.Status != HttpStatusCode.OK || reply.Body?["result"] is not JsonObject result)
        {
            throw BackendTransport.Failure(server, "rejected initialization");
        }

        var version = result["protocolVersion"]?.ToString() ?? protocol.Version;
        if (!settings.SupportedProtocolVersions.Contains(version)) throw BackendTransport.Failure(server, "negotiated an unsupported protocol version");

        var session = new BackendSession(reply.Headers.TryGetValues("Mcp-Session-Id", out var ids) ? ids.FirstOrDefault() : null, version);
        await transport.SendAsync(server, "notifications/initialized", null, LegacyHeaders(session), capability, context, notification: true);

        agentSession.BackendSessions[key] = session;
        await sessions.SaveAsync(agentSession, context.Http.RequestAborted);
        return session;
    }

    /// <summary>
    /// The session that holds backend sessions: the agent's own session (legacy agents), or a scope per agent identity,
    /// subject and environment (modern agents), kept in the same store under the same lifetimes.
    /// </summary>
    private async Task<GatewaySession> AgentSessionAsync(GatewayContext context)
    {
        if (context.Session is { } session) return session;
        if (context.Items.TryGetValue(ScopeItem, out var cached) && cached is GatewaySession scope) return scope;

        var settings = gatewayOptions.Value;
        var actor = context.RequiredActor;
        var idHash = "scope-" + Sha256Hex.OfParts(actor.Issuer, actor.Subject, context.Subject?.Issuer, context.Subject?.Subject, settings.Environment);
        var now = clock.GetUtcNow();
        var stored = await sessions.FindAsync(idHash, context.Http.RequestAborted);
        if (stored is null || !SessionLifetime.IsAlive(stored, settings, now))
        {
            stored = new GatewaySession
            {
                IdHash = idHash,
                ActorPrincipal = actor.Subject,
                ActorIssuer = actor.Issuer,
                Environment = settings.Environment,
                ProtocolVersion = context.ProtocolVersion ?? string.Empty,
                CreatedAt = now,
                LastSeenAt = now,
            };
            await sessions.SaveAsync(stored, context.Http.RequestAborted);
        }
        else if (now - stored.LastSeenAt > TimeSpan.FromMinutes(1))
        {
            stored.LastSeenAt = now;
            await sessions.SaveAsync(stored, context.Http.RequestAborted);
        }

        context.Items[ScopeItem] = stored;
        return stored;
    }

    /// <summary>
    /// Removes a backend session the server no longer recognizes.
    /// </summary>
    private async Task ForgetSessionAsync(CatalogServerDto server, GatewayContext context)
    {
        var agentSession = await AgentSessionAsync(context);
        agentSession.BackendSessions.Remove(BackendSessionKey(server, context));
        await sessions.SaveAsync(agentSession, context.Http.RequestAborted);
    }

    /// <summary>
    /// The key of a backend session within an agent session: the server and, when the agent acts for a person, a hash of
    /// that person's issuer and subject, so people sharing one agent session never share a backend's session state.
    /// </summary>
    private static string BackendSessionKey(CatalogServerDto server, GatewayContext context) =>
        context.Subject is { } subject ? $"{server.Key}/{Sha256Hex.OfParts(subject.Issuer, subject.Subject)}" : server.Key;

    /// <summary>
    /// Sends a request within an established legacy backend session.
    /// </summary>
    private Task<BackendReply> SendLegacyAsync(
        CatalogServerDto server, BackendSession session, string method, JsonObject parameters, ICatalogCapabilityDto capability, GatewayContext context, Func<JsonObject, Task>? onProgress = null) =>
        transport.SendAsync(server, method, parameters, LegacyHeaders(session), capability, context, onProgress: onProgress);

    /// <summary>
    /// Headers of a legacy session request.
    /// </summary>
    private static Dictionary<string, string> LegacyHeaders(BackendSession session)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["MCP-Protocol-Version"] = session.ProtocolVersion };
        if (session.SessionId is not null) headers["Mcp-Session-Id"] = session.SessionId;
        return headers;
    }

    /// <summary>
    /// A copy of the parameters without the named fields.
    /// </summary>
    private static JsonObject Without(JsonObject parameters, IEnumerable<string> fields)
    {
        var copy = (JsonObject)parameters.DeepClone();
        foreach (var field in fields) copy.Remove(field);
        return copy;
    }
}
