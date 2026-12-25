namespace Observability.Web.Hosting;

/// <summary>
/// Control-plane UI settings (<c>ControlPlaneUi</c> section).
/// </summary>
public sealed class UiOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "ControlPlaneUi";

    /// <summary>The control-plane API.</summary>
    public string ApiUrl { get; set; } = string.Empty;

    /// <summary>The workforce identity provider (OIDC authority).</summary>
    public string Authority { get; set; } = string.Empty;

    /// <summary>The UI's client id at the identity provider.</summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>File holding the client secret, mounted from the secret store. Use this or <see cref="ClientAssertionFile"/>.</summary>
    public string ClientSecretFile { get; set; } = string.Empty;

    /// <summary>
    /// File holding a signed client assertion, re-read for every code redemption: the workload identity's projected
    /// token (<c>AZURE_FEDERATED_TOKEN_FILE</c>) when the app registration trusts it with a federated credential, so
    /// no client secret exists. Use this or <see cref="ClientSecretFile"/>.
    /// </summary>
    public string ClientAssertionFile { get; set; } = string.Empty;

    /// <summary>Scope of the control-plane API, so the access token is issued for it.</summary>
    public string ApiScope { get; set; } = string.Empty;

    /// <summary>The registry API. Empty turns the registry pages off.</summary>
    public string RegistryUrl { get; set; } = string.Empty;

    /// <summary>Scope of the registry API; required with <see cref="RegistryUrl"/>.</summary>
    public string RegistryScope { get; set; } = string.Empty;

    /// <summary>
    /// Scope that makes the identity provider issue the refresh token redeemed for the registry token at sign-in. Empty for
    /// a provider that issues one anyway.
    /// </summary>
    public string RefreshScope { get; set; } = "offline_access";

    /// <summary>Whether the registry pages are on.</summary>
    public bool RegistryEnabled => !string.IsNullOrWhiteSpace(RegistryUrl);

    /// <summary>Whether the identity provider's metadata must be fetched over HTTPS.</summary>
    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>Longest a session lasts before the user signs in again, in hours; a session also ends with its access token.</summary>
    public int SessionHours { get; set; } = 8;

    /// <summary>Redis holding the shared key ring that encrypts session cookies across replicas; required outside development.</summary>
    public string? DataProtectionRedis { get; set; }

    /// <summary>
    /// File holding the certificate (PKCS#12, mounted from the key vault) that encrypts the key ring at rest, so read
    /// access to Redis alone cannot decrypt or forge session cookies; required with <see cref="DataProtectionRedis"/>.
    /// </summary>
    public string? DataProtectionCertificateFile { get; set; }

    /// <summary>Whether to honor <c>X-Forwarded-*</c> headers; set only when the ingress is the one path to the pods.</summary>
    public bool TrustForwardedHeaders { get; set; }

    /// <summary>
    /// Refuses incomplete or insecure settings.
    /// </summary>
    /// <param name="development">Whether the host runs in development.</param>
    /// <exception cref="InvalidOperationException">When a setting is missing or insecure.</exception>
    public void Validate(bool development)
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException($"{SectionName}:{message}");
        }

        Require(IsHttps(ApiUrl) || (development && IsLoopback(ApiUrl)), "ApiUrl must be an absolute HTTPS URL.");
        Require(IsHttps(Authority) || (!RequireHttpsMetadata && Uri.IsWellFormedUriString(Authority, UriKind.Absolute)), "Authority must be an absolute HTTPS URL.");
        Require(!string.IsNullOrWhiteSpace(ClientId), "ClientId is required.");
        Require(string.IsNullOrWhiteSpace(ClientSecretFile) != string.IsNullOrWhiteSpace(ClientAssertionFile), "set one of ClientSecretFile and ClientAssertionFile.");
        Require(string.IsNullOrWhiteSpace(ClientSecretFile) || development || File.Exists(ClientSecretFile), "ClientSecretFile must name the mounted client secret.");
        Require(string.IsNullOrWhiteSpace(ClientAssertionFile) || development || File.Exists(ClientAssertionFile), "ClientAssertionFile must name the projected workload identity token.");
        Require(!string.IsNullOrWhiteSpace(ApiScope), "ApiScope is required.");
        Require(!RegistryEnabled || IsHttps(RegistryUrl) || (development && IsLoopback(RegistryUrl)), "RegistryUrl must be an absolute HTTPS URL.");
        Require(RegistryEnabled != string.IsNullOrWhiteSpace(RegistryScope), "RegistryUrl and RegistryScope go together.");
        Require(SessionHours is >= 1 and <= 24, "SessionHours must be between 1 and 24.");
        Require(development || !string.IsNullOrWhiteSpace(DataProtectionRedis), "DataProtectionRedis is required outside development, so every replica can read the session cookie.");
        Require(string.IsNullOrWhiteSpace(DataProtectionRedis) || (!string.IsNullOrWhiteSpace(DataProtectionCertificateFile) && (development || File.Exists(DataProtectionCertificateFile))),
            "DataProtectionCertificateFile must name the mounted certificate that encrypts the key ring in Redis.");
    }

    private static bool IsLoopback(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsLoopback;

    private static bool IsHttps(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
}
