using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using McpServer.Sdk.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace McpServer.Sdk.Identity;

/// <summary>
/// Checks that a request arrived over the gateway's mutual-TLS channel (MS-05, ADR-0002): the client certificate's
/// SHA-256 thumbprint must be one of the gateway's. Under token exchange this is also what makes the agent principal
/// header trustworthy, since only the gateway can send it. Behind a sidecar, the forwarded certificate header is read
/// only from a loopback peer.
/// </summary>
/// <param name="options">Connector options.</param>
public sealed class GatewayChannel(IOptions<ConnectorOptions> options)
{
    private readonly GatewayChannelOptions _options = options.Value.Gateway;

    private readonly HashSet<string> _thumbprints = options.Value.Gateway.Thumbprints.Select(t => t.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Refuses a request that did not come from the gateway.
    /// </summary>
    /// <param name="http">HTTP context.</param>
    /// <exception cref="McpServerDenial">When the gateway's certificate is absent or unknown.</exception>
    public void Verify(HttpContext http)
    {
        if (_options.AllowWithoutCertificate) return;
        var thumbprint = _options.CertificateSource == GatewayCertificateSource.ForwardedHeader
            ? FromSidecar(http) ? ForwardedClientCert.LastHash(http.Request.Headers[_options.ForwardedHeader].ToString()) : null
            : http.Connection.ClientCertificate is { } certificate && Current(certificate) ? Convert.ToHexString(SHA256.HashData(certificate.RawData)) : null;

        if (thumbprint is null || !_thumbprints.Contains(thumbprint.ToUpperInvariant()))
        {
            throw McpServerDenial.Forbidden(McpServerReasons.GatewayChannelRequired, "Requests must come through the MCP gateway.");
        }
    }

    /// <summary>
    /// Returns whether a pinned certificate is inside its validity period (pinning replaces chain validation, not expiry).
    /// </summary>
    private static bool Current(X509Certificate2 certificate)
    {
        var now = DateTime.Now;
        return certificate.NotBefore <= now && now <= certificate.NotAfter;
    }

    /// <summary>
    /// Returns whether the request came from the pod's own sidecar: the forwarded header is believed only from a
    /// loopback peer, since anyone else reaching the port could send it.
    /// </summary>
    private static bool FromSidecar(HttpContext http) => http.Connection.RemoteIpAddress is { } peer && IPAddress.IsLoopback(peer);
}
