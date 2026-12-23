namespace Registry.Domain.Catalog;

/// <summary>
/// How the gateway forwards caller credentials to an MCP server (ADR-0002).
/// </summary>
public enum CredentialForwarding
{
    /// <summary>RFC 8693 exchange at the subject's IdP for a token audience-bound to this server (default; most secure).</summary>
    TokenExchange,

    /// <summary>Both tokens forwarded unchanged over mTLS. Needs an unexpired exception when the server handles regulated data.</summary>
    PassthroughMtls,

    /// <summary>
    /// For third-party targets that cannot accept a federated token (ID-07): the gateway injects a credential it holds
    /// (<see cref="InjectedCredential"/>) and forwards neither caller token. Needs an unexpired exception when the
    /// server handles regulated data, because the target cannot see who the human is.
    /// </summary>
    GatewayInjected,
}

/// <summary>
/// Catalog lifecycle of an MCP server.
/// </summary>
public enum ServerStatus
{
    /// <summary>Registered but not routable.</summary>
    Draft,

    /// <summary>Routable through the gateway.</summary>
    Active,

    /// <summary>Permanently removed from routing.</summary>
    Retired,
}

/// <summary>
/// Attestation state of an individual tool (identity-attestation). Only attested tools are discoverable.
/// </summary>
public enum ToolAttestationStatus
{
    /// <summary>Awaiting attestation.</summary>
    Pending,

    /// <summary>Attested; may be exposed to agents.</summary>
    Attested,

    /// <summary>Attestation lapsed; hidden until re-attested.</summary>
    Expired,
}
