using Platform.Policy;

namespace McpServer.Sdk;

/// <summary>
/// Who the connector is and how the gateway reaches it, bound from <c>McpServer</c> (ADR-0020). Everything else the
/// security primitives need comes from the shared platform sections: <c>IdentityProviders</c> (HI-04 issuer set),
/// <c>Registry</c> (access contracts), <c>Audit</c> and <c>Telemetry</c>.
/// </summary>
public sealed class ConnectorOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "McpServer";

    /// <summary>Catalog key of this server (the tool namespace in the registry).</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Server version (semantic).</summary>
    public string Version { get; set; } = "1.0.0";

    /// <summary>Owner mailbox recorded in the catalog (MS-O02).</summary>
    public string OwnerEmail { get; set; } = string.Empty;

    /// <summary>Runbook link recorded in the catalog (MS-O02).</summary>
    public string? RunbookUrl { get; set; }

    /// <summary>On-call rotation recorded in the catalog (MS-O02).</summary>
    public string? OnCall { get; set; }

    /// <summary>Public MCP endpoint the gateway calls (recorded in the catalog).</summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>
    /// This server's token audience (resource indicator, RFC 8707). Tokens issued for any other audience are refused
    /// (MS-01), and protected-resource metadata publishes it as the resource.
    /// </summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>Deployment environment; agents registered for another environment are refused.</summary>
    public string Environment { get; set; } = PolicyEnvironments.Production;

    /// <summary>
    /// How the gateway forwards the caller (ADR-0002): <c>token-exchange</c> (default: an audience-bound token for the
    /// person and the agent principal in <see cref="ActorHeader"/>) or <c>passthrough-mtls</c> (both caller tokens).
    /// </summary>
    public string Forwarding { get; set; } = CredentialForwardingNames.TokenExchange;

    /// <summary>Header carrying the validated agent principal under token exchange.</summary>
    public string ActorHeader { get; set; } = "X-Agent-Principal";

    /// <summary>Header carrying the subject token under passthrough.</summary>
    public string SubjectTokenHeader { get; set; } = "X-Subject-Token";

    /// <summary>Path the MCP endpoint is mapped to.</summary>
    public string Path { get; set; } = "/mcp";

    /// <summary>Largest request body read, in bytes.</summary>
    public long MaxRequestBytes { get; set; } = 1024 * 1024;

    /// <summary>How the connector proves that a request came from the gateway.</summary>
    public GatewayChannelOptions Gateway { get; set; } = new();

    /// <summary>
    /// The PHI-class scope that lets a caller receive identifiers (GR-07). Without it on the token, every property
    /// marked <c>[Identifier]</c> is removed; when unset, no caller re-identifies.
    /// </summary>
    public string? ReidentificationScope { get; set; }

    /// <summary>
    /// Checks the options. Called at startup; an invalid connector does not start.
    /// </summary>
    /// <param name="isDevelopment">Whether the host runs in the Development environment.</param>
    /// <exception cref="InvalidOperationException">On a missing or insecure setting.</exception>
    public void Validate(bool isDevelopment)
    {
        Require(Key, nameof(Key));
        Require(Name, nameof(Name));
        Require(Audience, nameof(Audience));
        Require(OwnerEmail, nameof(OwnerEmail));
        if (Forwarding is not (CredentialForwardingNames.TokenExchange or CredentialForwardingNames.PassthroughMtls))
        {
            throw Invalid($"Forwarding must be {CredentialForwardingNames.TokenExchange} or {CredentialForwardingNames.PassthroughMtls}; gateway-injected targets are third parties, not connectors");
        }

        if (!Path.StartsWith('/')) throw Invalid("Path must start with '/'");
        if (MaxRequestBytes <= 0) throw Invalid("MaxRequestBytes must be positive");
        if (ReidentificationScope is not null && string.IsNullOrWhiteSpace(ReidentificationScope)) throw Invalid("ReidentificationScope cannot be blank");
        Gateway.Validate(isDevelopment);
    }

    /// <summary>
    /// Throws when a required setting is missing.
    /// </summary>
    private static void Require(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value)) throw Invalid($"{name} is required");
    }

    /// <summary>
    /// Creates a configuration error.
    /// </summary>
    internal static InvalidOperationException Invalid(string problem) => new($"{SectionName}: {problem}.");
}

/// <summary>
/// The gateway channel (MS-05, ADR-0002): only the gateway's client certificate may reach the connector, so a request
/// that did not come through the gateway is refused even on a network path that should not exist.
/// </summary>
public sealed class GatewayChannelOptions
{
    /// <summary>Where the gateway's certificate is seen.</summary>
    public GatewayCertificateSource CertificateSource { get; set; } = GatewayCertificateSource.Connection;

    /// <summary>
    /// SHA-256 thumbprints (hex) of the gateway client certificates accepted. Several allow rotation without downtime.
    /// </summary>
    public List<string> Thumbprints { get; set; } = [];

    /// <summary>Header a TLS-terminating sidecar sets with the client certificate hash (Envoy's <c>Hash=</c> field).</summary>
    public string ForwardedHeader { get; set; } = "X-Forwarded-Client-Cert";

    /// <summary>
    /// Turns the certificate check off. Allowed only in the Development environment, for running a connector on a
    /// laptop; startup fails anywhere else.
    /// </summary>
    public bool AllowWithoutCertificate { get; set; }

    /// <summary>
    /// Checks the channel settings.
    /// </summary>
    /// <param name="isDevelopment">Whether the host runs in the Development environment.</param>
    /// <exception cref="InvalidOperationException">On an empty or malformed thumbprint list, or a disabled check outside Development.</exception>
    public void Validate(bool isDevelopment)
    {
        if (AllowWithoutCertificate)
        {
            if (!isDevelopment) throw ConnectorOptions.Invalid("Gateway:AllowWithoutCertificate is allowed only in the Development environment");
            return;
        }

        if (Thumbprints.Count == 0) throw ConnectorOptions.Invalid("Gateway:Thumbprints must list the gateway's client certificate (SHA-256)");
        if (Thumbprints.Any(t => t.Length != 64 || !t.All(Uri.IsHexDigit))) throw ConnectorOptions.Invalid("Gateway:Thumbprints must be SHA-256 hex values");
    }
}

/// <summary>
/// Where the gateway's client certificate is read.
/// </summary>
public enum GatewayCertificateSource
{
    /// <summary>The TLS connection (Kestrel terminates mutual TLS).</summary>
    Connection,

    /// <summary>
    /// A header set by a TLS-terminating sidecar on the pod (service mesh); never trust it without one. It is read only
    /// from a loopback peer, and the connector should listen on 127.0.0.1 so nothing but the sidecar reaches it.
    /// </summary>
    ForwardedHeader,
}
