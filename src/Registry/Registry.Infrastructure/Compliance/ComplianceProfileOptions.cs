namespace Registry.Infrastructure.Compliance;

/// <summary>
/// Deployment-level compliance settings bound from the <c>ComplianceProfiles</c> configuration section.
/// </summary>
public sealed class ComplianceProfileOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "ComplianceProfiles";

    /// <summary>Directory holding <c>{id}.yaml</c> profile files; relative paths resolve from the content root.</summary>
    public string Directory { get; set; } = "config/compliance-profiles";

    /// <summary>Ids of the profiles to activate, e.g. <c>["hipaa"]</c> or <c>["pci-dss", "glba"]</c>.</summary>
    public List<string> Active { get; set; } = [];

    /// <summary>Legally approved retention period, only used to resolve a retention conflict between profiles.</summary>
    public RetentionOverrideOptions? RetentionOverride { get; set; }
}

/// <summary>
/// Configuration shape of a retention override.
/// </summary>
public sealed class RetentionOverrideOptions
{
    /// <summary>Retention period in years.</summary>
    public int Years { get; set; }

    /// <summary>Reference to the legal approval (ticket or document id).</summary>
    public string ApprovalReference { get; set; } = string.Empty;
}
