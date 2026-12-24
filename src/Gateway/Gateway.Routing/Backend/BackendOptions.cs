namespace Gateway.Routing.Backend;

/// <summary>
/// How the gateway connects to backend MCP servers, bound from <c>Backend</c>. Defaults are the secure production values.
/// </summary>
public sealed class BackendOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Backend";

    /// <summary>Deprecated (ADR-0011): <c>false</c> turns backend-mtls off. Set backend-mtls in the controls file instead.</summary>
    public bool RequireMutualTls { get; set; } = true;

    /// <summary>Path to the PFX client certificate (mounted from Key Vault via the CSI driver).</summary>
    public string? ClientCertificatePath { get; set; }

    /// <summary>Environment variable holding the PFX password.</summary>
    public string ClientCertificatePasswordVariable { get; set; } = "BACKEND_CLIENT_CERT_PASSWORD";

    /// <summary>Permit <c>http://</c> backends (local development only). Default off.</summary>
    public bool AllowInsecureBackends { get; set; }

    /// <summary>Timeout for a single backend call.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Largest backend response accepted.</summary>
    public int MaxResponseBytes { get; set; } = 10 * 1024 * 1024;

    /// <summary>Consecutive failures after which a server's circuit opens (its tools fail fast, others are unaffected).</summary>
    public int CircuitFailureThreshold { get; set; } = 5;

    /// <summary>How long an open circuit refuses calls before letting a probe through.</summary>
    public TimeSpan CircuitOpenDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Deprecated (ADR-0011): <c>false</c> turns manifest-pinning off. Set manifest-pinning in the controls file instead.</summary>
    public bool VerifyManifests { get; set; } = true;

    /// <summary>How long a manifest verification verdict is reused before the server is checked again.</summary>
    public TimeSpan ManifestVerificationTtl { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How long a backend's detected protocol era and revision are reused before it is probed again.</summary>
    public TimeSpan ProtocolCacheTtl { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// Fails startup when mutual TLS is required but no certificate is configured.
    /// </summary>
    /// <param name="requireMutualTls">Whether backend-mtls is enforced.</param>
    /// <exception cref="InvalidOperationException">When the configuration is not secure enough to start.</exception>
    public void Validate(bool requireMutualTls)
    {
        if (requireMutualTls && string.IsNullOrWhiteSpace(ClientCertificatePath))
        {
            throw new InvalidOperationException("backend-mtls (backend mutual TLS) is enforced but Backend:ClientCertificatePath is not set.");
        }
    }
}
