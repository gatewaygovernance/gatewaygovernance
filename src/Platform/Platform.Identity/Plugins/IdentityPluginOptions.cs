namespace Platform.Identity.Plugins;

/// <summary>
/// Custom identity-provider plugins (plan items 3.6 and 3.12), bound from <c>IdentityPlugins</c>. Every assembly in the
/// directory must be both listed by SHA-256 and signed by a trusted key; otherwise the gateway does not start.
/// </summary>
public sealed class IdentityPluginOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "IdentityPlugins";

    /// <summary>Directory holding plugin assemblies (<c>*.dll</c>) and their detached signatures (<c>*.dll.sig</c>). Unset: no plugins.</summary>
    public string? Directory { get; set; }

    /// <summary>PEM public keys (ECDSA P-256/P-384 or RSA) trusted to sign plugins.</summary>
    public List<string> TrustedSigningKeys { get; set; } = [];

    /// <summary>SHA-256 (hex) of every assembly allowed to load.</summary>
    public List<string> AllowedSha256 { get; set; } = [];
}
