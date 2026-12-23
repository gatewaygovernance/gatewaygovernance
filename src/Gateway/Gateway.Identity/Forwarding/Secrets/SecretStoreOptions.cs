namespace Gateway.Identity.Forwarding.Secrets;

/// <summary>
/// Settings for the mounted secret store, bound from <c>CredentialInjection</c>.
/// </summary>
public sealed class SecretStoreOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "CredentialInjection";

    /// <summary>Directory where the secret sync mounts one file per secret (file name = secret reference).</summary>
    public string SecretsDirectory { get; set; } = "/mnt/secrets/third-party";

    /// <summary>How long a value is reused before the file is read again, so rotations (SC-02) apply without restart.</summary>
    public TimeSpan RefreshInterval { get; set; } = TimeSpan.FromMinutes(1);
}
