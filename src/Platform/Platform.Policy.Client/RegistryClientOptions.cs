namespace Platform.Policy.Client;

/// <summary>
/// How the gateway reaches and authenticates to the registry, bound from <c>Registry</c>.
/// </summary>
public sealed class RegistryClientOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Registry";

    /// <summary>Registry base URL (HTTPS in every deployed environment).</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>Authentication mode.</summary>
    public RegistryAuthMode AuthMode { get; set; } = RegistryAuthMode.ManagedIdentity;

    /// <summary>Scope requested for the registry (e.g. <c>api://mcp-registry/.default</c>).</summary>
    public string Scope { get; set; } = string.Empty;

    /// <summary>OAuth token endpoint (client-credentials mode).</summary>
    public string? TokenEndpoint { get; set; }

    /// <summary>Client id (client-credentials mode).</summary>
    public string? ClientId { get; set; }

    /// <summary>Client secret (client-credentials mode; supply from a secret store, never commit).</summary>
    public string? ClientSecret { get; set; }

    /// <summary>Per-request timeout.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// Registry authentication modes.
/// </summary>
public enum RegistryAuthMode
{
    /// <summary>Azure managed identity / workload identity (production; no secrets).</summary>
    ManagedIdentity,

    /// <summary>OAuth client credentials against a token endpoint (Keycloak / local development).</summary>
    ClientCredentials,

    /// <summary>No token (tests against an in-process fake registry only).</summary>
    None,
}
