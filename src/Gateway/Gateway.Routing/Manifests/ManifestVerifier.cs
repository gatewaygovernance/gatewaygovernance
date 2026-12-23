using System.Text.Json;
using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.Controls;
using Gateway.Core.Errors;
using Gateway.Core.Pipeline;
using Gateway.Routing.Backend;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Messaging;
using Platform.Security.Hashing;
using Platform.Security.Manifests;
using Platform.Policy;

namespace Gateway.Routing.Manifests;

/// <summary>
/// Rug-pull defense (plan item 5.6, C7) for every capability kind: a server may change what it tells models about a
/// tool, prompt or resource after it was reviewed and pinned. Before routing a request, the gateway checks (once per
/// verification period and kind, fleet-wide) that the server still advertises each catalog entry of that kind exactly
/// as pinned:
/// <list type="bullet">
/// <item>tools via <c>tools/list</c> (name, description, schemas);</item>
/// <item>prompts via <c>prompts/list</c> (name, description, arguments);</item>
/// <item>resources via <c>resources/list</c> and <c>resources/templates/list</c> (name, URI or template, description,
/// MIME type).</item>
/// </list>
/// A changed or missing entry is withheld from discovery and refused, and a <c>tool-manifest-mismatch</c> event (with
/// its <c>kind</c>) lets the registry pull its attestation for every gateway.
/// </summary>
/// <param name="backend">Backend client.</param>
/// <param name="verdicts">Shared verdict store.</param>
/// <param name="transport">Integration event transport.</param>
/// <param name="options">Backend options.</param>
/// <param name="controls">The gateway's controls (manifest-pinning mode per server).</param>
/// <param name="clock">Time source.</param>
/// <param name="logger">Logger.</param>
public sealed class ManifestVerifier(
    McpBackendClient backend,
    IManifestVerdictStore verdicts,
    IIntegrationEventTransport transport,
    IOptions<BackendOptions> options,
    IControls controls,
    TimeProvider clock,
    ILogger<ManifestVerifier> logger)
{
    /// <summary>
    /// Ensures a capability is advertised as pinned, verifying the server's capabilities of that kind when no recent
    /// verdict exists.
    /// </summary>
    /// <param name="server">Server.</param>
    /// <param name="kind">Capability kind.</param>
    /// <param name="capability">Catalog capability (server-side name).</param>
    /// <param name="context">Request context (credentials for listing).</param>
    /// <returns>A task completing when the capability is verified.</returns>
    /// <exception cref="GatewayRejection">403 <c>manifest_mismatch</c> when it is changed or missing.</exception>
    public async Task EnsureVerifiedAsync(CatalogServerDto server, string kind, ICatalogCapabilityDto capability, GatewayContext context)
    {
        var mode = Mode(server);
        if (mode == ControlMode.Off) return;

        var fingerprint = Fingerprint(server, kind);
        var current = await verdicts.GetAsync(fingerprint, context.Http.RequestAborted) ?? await VerifyAsync(server, kind, capability, fingerprint, context);
        if (current.GetValueOrDefault(capability.Name) != ManifestStatus.Verified)
        {
            if (mode == ControlMode.Audit)
            {
                ControlAudit.Record(context, GatewayControls.ManifestPinning, GatewayReasons.ManifestMismatch);
                return;
            }

            throw GatewayRejection.Forbidden(
                GatewayReasons.ManifestMismatch,
                $"The {kind} '{capability.Name}' on server '{server.Key}' does not match its registered definition and is withheld.");
        }
    }

    /// <summary>
    /// Returns the capabilities of a kind withheld by a stored verdict (no backend call; unverified servers withhold
    /// nothing until first use, which verifies them).
    /// </summary>
    /// <param name="server">Server.</param>
    /// <param name="kind">Capability kind.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Withheld capability names.</returns>
    public async Task<IReadOnlySet<string>> WithheldAsync(CatalogServerDto server, string kind, CancellationToken cancellationToken)
    {
        if (Mode(server) != ControlMode.Enforce) return new HashSet<string>();
        var current = await verdicts.GetAsync(Fingerprint(server, kind), cancellationToken);
        return current?.Where(v => v.Value != ManifestStatus.Verified).Select(v => v.Key).ToHashSet(StringComparer.Ordinal) ?? [];
    }

    /// <summary>
    /// Returns withheld capabilities of a kind for several servers (for list methods).
    /// </summary>
    /// <param name="servers">Servers.</param>
    /// <param name="kind">Capability kind.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Withheld names by server key.</returns>
    public async Task<IReadOnlyDictionary<string, IReadOnlySet<string>>> WithheldByServerAsync(IEnumerable<CatalogServerDto> servers, string kind, CancellationToken cancellationToken)
    {
        var withheld = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach (var server in servers.DistinctBy(s => s.Key))
        {
            withheld[server.Key] = await WithheldAsync(server, kind, cancellationToken);
        }

        return withheld;
    }

    /// <summary>
    /// Lists the server's capabilities of a kind, compares each catalog entry's manifest, stores and reports the verdicts.
    /// </summary>
    /// <summary>
    /// Returns the manifest-pinning mode for a server.
    /// </summary>
    private ControlMode Mode(CatalogServerDto server) => controls.ModeFor(GatewayControls.ManifestPinning, ControlTarget.Server(server.Key));

    private async Task<IReadOnlyDictionary<string, ManifestStatus>> VerifyAsync(
        CatalogServerDto server, string kind, ICatalogCapabilityDto capability, string fingerprint, GatewayContext context)
    {
        var advertised = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (method, field) in ListMethods(kind))
        {
            foreach (var item in await backend.ListAsync(server, method, field, capability, context))
            {
                if (item["name"] is JsonValue name && name.TryGetValue<string>(out var text)) advertised.TryAdd(text, Hash(kind, item));
            }
        }

        var pinned = server.OfKind(kind).ToList();
        var result = pinned.ToDictionary(
            entry => entry.Name,
            entry => advertised.TryGetValue(entry.Name, out var hash)
                ? string.Equals(hash, entry.ManifestHash, StringComparison.Ordinal) ? ManifestStatus.Verified : ManifestStatus.Mismatch
                : ManifestStatus.Missing,
            StringComparer.Ordinal);

        await verdicts.SetAsync(fingerprint, result, options.Value.ManifestVerificationTtl, context.Http.RequestAborted);
        foreach (var status in result.Values)
        {
            GatewayTelemetry.ManifestVerdicts.Add(1, new KeyValuePair<string, object?>("status", status.ToString().ToLowerInvariant()), new KeyValuePair<string, object?>("kind", kind));
        }

        foreach (var entry in pinned.Where(e => result[e.Name] == ManifestStatus.Mismatch))
        {
            logger.LogWarning("Server {Server} advertises {Kind} {Name} differently from its pinned manifest; withholding it.", server.Key, kind, entry.Name);
            await PublishMismatchAsync(server, kind, entry, advertised[entry.Name]);
        }

        return result;
    }

    /// <summary>
    /// The list methods (and result fields) that advertise a kind.
    /// </summary>
    private static (string Method, string Field)[] ListMethods(string kind) => kind switch
    {
        CapabilityKinds.Prompt => [("prompts/list", "prompts")],
        CapabilityKinds.Resource => [("resources/list", "resources"), ("resources/templates/list", "resourceTemplates")],
        _ => [("tools/list", "tools")],
    };

    /// <summary>
    /// Hashes an advertised descriptor exactly as the registry hashes registrations.
    /// </summary>
    private static string Hash(string kind, JsonObject item) => kind switch
    {
        CapabilityKinds.Prompt => PromptManifestHash.ComputeAdvertised(item),
        CapabilityKinds.Resource => ResourceManifestHash.ComputeAdvertised(item),
        _ => ToolManifestHash.Compute(item["name"]!.GetValue<string>(), item["description"]?.GetValue<string>(), item["inputSchema"], item["outputSchema"]),
    };

    /// <summary>
    /// Publishes the mismatch so the registry can flag the capability (best effort; it is withheld regardless).
    /// </summary>
    private async Task PublishMismatchAsync(CatalogServerDto server, string kind, ICatalogCapabilityDto entry, string advertisedHash)
    {
        var payload = JsonSerializer.Serialize(new
        {
            serverKey = server.Key,
            serverVersion = server.Version,
            kind,
            toolName = entry.Name,
            pinnedHash = entry.ManifestHash,
            advertisedHash,
        });
        try
        {
            await transport.PublishAsync(new IntegrationEvent(Guid.NewGuid(), IntegrationTopics.ToolManifestMismatch, "ToolManifestMismatch", clock.GetUtcNow(), payload), CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to publish manifest mismatch for {Server}/{Kind}/{Name}.", server.Key, kind, entry.Name);
        }
    }

    /// <summary>
    /// Fingerprint of a server's pinned manifest for one kind (version plus every pinned hash of that kind), so a
    /// re-registration starts fresh.
    /// </summary>
    private static string Fingerprint(CatalogServerDto server, string kind) =>
        $"{server.Key}:{kind}:{Sha256Hex.OfParts([server.Version, .. server.OfKind(kind).Select(e => $"{e.Name}={e.ManifestHash}").Order(StringComparer.Ordinal)])}";
}
