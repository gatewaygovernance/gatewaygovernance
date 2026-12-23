namespace Gateway.Admin;

/// <summary>
/// Admin plane settings, bound from <c>Admin</c>. The admin plane is only mapped when <see cref="Port"/> is set, and only
/// answers to requests received on that port's listener (exposed through a separate, internal-only Service).
/// </summary>
public sealed class AdminOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Admin";

    /// <summary>Port the admin endpoints answer on; 0 disables the admin plane.</summary>
    public int Port { get; set; }

    /// <summary>Token authority for administrators (e.g. the Entra tenant).</summary>
    public string Authority { get; set; } = string.Empty;

    /// <summary>Expected audience of admin tokens.</summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>Require HTTPS metadata (only disable for local development).</summary>
    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>Role an administrator must hold.</summary>
    public string RequiredRole { get; set; } = "Gateway.Admin";

    /// <summary>Deprecated (ADR-0011): <c>false</c> turns admin-mfa off. Set admin-mfa in the controls file instead.</summary>
    public bool RequireMfa { get; set; } = true;

    /// <summary>App role of the reconciliation job, which may read (never change) enforcement state.</summary>
    public string ReconcilerRole { get; set; } = "Gateway.Reconciler";

    /// <summary>Accepted <c>amr</c> values proving MFA.</summary>
    public List<string> MfaMethods { get; set; } = ["mfa", "otp", "hwk", "fido"];
}
