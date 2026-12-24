using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Platform.Security.Manifests;

namespace Registry.Domain.Catalog;

/// <summary>
/// The server manifest a build pipeline signs (manifest-signature, ADR-0013 decision 3): the catalog key and version, the declared
/// stack, and every capability's pinned manifest hash. The digest is the SHA-256 (lower-case hex) of its canonical JSON,
/// so a signer can reproduce it from the registration it submits.
/// </summary>
public static class ServerManifest
{
    /// <summary>
    /// Returns the canonical manifest JSON.
    /// </summary>
    /// <param name="server">Server.</param>
    /// <returns>Canonical JSON.</returns>
    public static string Canonical(McpServer server)
    {
        var manifest = new JsonObject
        {
            ["key"] = server.Key,
            ["version"] = server.Version,
            ["stack"] = new JsonObject
            {
                ["sdkName"] = server.Stack?.SdkName,
                ["sdkVersion"] = server.Stack?.SdkVersion,
                ["scaffoldVersion"] = server.Stack?.ScaffoldVersion,
                ["protocolVersion"] = server.Stack?.ProtocolVersion,
            },
            ["capabilities"] = new JsonArray([.. server.Capabilities
                .Select(c => $"{CapabilityRules.Label(c.Kind)}:{c.Name}:{c.ManifestHash}")
                .Order(StringComparer.Ordinal)
                .Select(entry => JsonValue.Create(entry))]),
        };
        return CanonicalJson.Canonicalize(manifest);
    }

    /// <summary>
    /// Returns the manifest digest.
    /// </summary>
    /// <param name="server">Server.</param>
    /// <returns>Lower-case hex SHA-256 of <see cref="Canonical"/>.</returns>
    public static string Digest(McpServer server) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(server))));
}
