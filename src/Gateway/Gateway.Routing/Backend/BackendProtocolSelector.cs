using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.Errors;
using Gateway.Core.Pipeline;
using Gateway.Core.Protocol;
using Microsoft.Extensions.Options;
using Platform.Policy;

namespace Gateway.Routing.Backend;

/// <summary>
/// The protocol revision the gateway speaks with a backend.
/// </summary>
/// <param name="Version">Revision (for a legacy backend, the one requested at <c>initialize</c>).</param>
public sealed record BackendProtocol(string Version)
{
    /// <summary>Whether the backend is spoken to statelessly.</summary>
    public bool IsModern => ProtocolVersions.IsModern(Version);
}

/// <summary>
/// Chooses the protocol era and revision per backend, independently of the agent's era (the gateway terminates the
/// agent's protocol and speaks its own to each server). The era is detected with <c>server/discover</c>, which has no
/// side effects, rather than by trying a real call that might not be idempotent:
/// <list type="bullet">
/// <item>a discovery result, or <c>UnsupportedProtocolVersion</c> listing versions, selects the newest common modern
/// revision, else the newest common legacy one;</item>
/// <item>400, 404 or 405 without a recognized modern error, or a JSON-RPC error answer, identifies a legacy server;</item>
/// <item>anything else (authentication failure, 5xx) fails the call and is not remembered.</item>
/// </list>
/// The choice is cached per server endpoint and catalog version and forgotten when the backend later rejects the
/// version.
/// </summary>
/// <param name="transport">Backend transport.</param>
/// <param name="gatewayOptions">Gateway options (supported versions, client identity).</param>
/// <param name="backendOptions">Backend options (cache lifetime).</param>
/// <param name="clock">Time source.</param>
public sealed class BackendProtocolSelector(BackendTransport transport, IOptions<GatewayOptions> gatewayOptions, IOptions<BackendOptions> backendOptions, TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, (BackendProtocol Protocol, DateTimeOffset Until)> _cache = new(StringComparer.Ordinal);

    /// <summary>
    /// Returns the protocol to use with a server, probing it when not cached.
    /// </summary>
    /// <param name="server">Server.</param>
    /// <param name="capability">Capability the call is for (selects the forwarding scope of the probe).</param>
    /// <param name="context">Gateway request context.</param>
    /// <returns>The protocol.</returns>
    public async Task<BackendProtocol> SelectAsync(CatalogServerDto server, ICatalogCapabilityDto capability, GatewayContext context)
    {
        var now = clock.GetUtcNow();
        if (_cache.TryGetValue(Key(server), out var cached) && cached.Until > now) return cached.Protocol;

        var protocol = await ProbeAsync(server, capability, context);
        _cache[Key(server)] = (protocol, now + backendOptions.Value.ProtocolCacheTtl);
        return protocol;
    }

    /// <summary>
    /// Forgets the cached choice for a server (it rejected the version in use).
    /// </summary>
    /// <param name="server">Server.</param>
    public void Forget(CatalogServerDto server) => _cache.TryRemove(Key(server), out _);

    /// <summary>
    /// Probes the server with <c>server/discover</c>.
    /// </summary>
    private async Task<BackendProtocol> ProbeAsync(CatalogServerDto server, ICatalogCapabilityDto capability, GatewayContext context)
    {
        var settings = gatewayOptions.Value;
        var ours = settings.SupportedProtocolVersions;
        var modern = ProtocolVersions.Modern(ours);
        var newestLegacy = ProtocolVersions.Legacy(ours).FirstOrDefault();
        if (modern.Count == 0) return Legacy(server, newestLegacy);

        var reply = await transport.SendAsync(
            server,
            "server/discover",
            ModernRequest.Parameters(new JsonObject(), modern[0], new JsonObject(), settings),
            ModernRequest.Headers(modern[0], "server/discover"),
            capability,
            context);

        if (reply.Body?["result"]?["supportedVersions"] is JsonArray offered) return Choose(server, ours, offered);
        if (reply.ErrorCode == GatewayErrorCodes.UnsupportedProtocolVersion && reply.Body?["error"]?["data"]?["supported"] is JsonArray supported)
        {
            return Choose(server, ours, supported);
        }

        var legacySignal = reply.Status is HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed
                           || (reply.Status == HttpStatusCode.OK && reply.Body?["error"] is JsonObject);
        return legacySignal
            ? Legacy(server, newestLegacy)
            : throw BackendTransport.Failure(server, $"rejected protocol discovery (HTTP {(int)reply.Status})");
    }

    /// <summary>
    /// Picks the newest common revision, preferring the modern era.
    /// </summary>
    private static BackendProtocol Choose(CatalogServerDto server, IEnumerable<string> ours, JsonArray offered)
    {
        var theirs = offered.Select(v => v is JsonValue value && value.TryGetValue<string>(out var text) ? text : null).OfType<string>().ToList();
        var version = ProtocolVersions.Newest(ours, theirs, modern: true) ?? ProtocolVersions.Newest(ours, theirs, modern: false);
        return version is not null
            ? new BackendProtocol(version)
            : throw BackendTransport.Failure(server, "supports no protocol version in common with the gateway");
    }

    /// <summary>
    /// A legacy protocol, when the gateway supports one.
    /// </summary>
    private static BackendProtocol Legacy(CatalogServerDto server, string? version) =>
        version is not null ? new BackendProtocol(version) : throw BackendTransport.Failure(server, "supports no protocol version in common with the gateway");

    /// <summary>
    /// Cache key: a re-registered server (new endpoint or version) is probed again.
    /// </summary>
    private static string Key(CatalogServerDto server) => $"{server.Key}|{server.Endpoint}|{server.Version}";
}
