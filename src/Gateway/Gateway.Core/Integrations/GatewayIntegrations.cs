namespace Gateway.Core.Integrations;

/// <summary>
/// The gateway's optional dependencies, named explicitly (ADR-0011 decision 4, section <c>Integrations</c>). The
/// gateway never infers from a missing setting that it runs standalone: a dropped registry URL must not silently turn
/// a governed deployment into an ungoverned one.
/// </summary>
public sealed class GatewayIntegrations
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Integrations";

    /// <summary>Policy from the AI Registry's policy API.</summary>
    public const string RegistryPolicy = "registry";

    /// <summary>Policy from a static file (no registry).</summary>
    public const string FilePolicy = "file";

    /// <summary>Where policy comes from: <c>registry</c> or <c>file</c>. Required; there is no default.</summary>
    public string? Policy { get; set; }

    /// <summary>Policy file path, with <c>Policy: file</c> only.</summary>
    public string? PolicyFile { get; set; }

    /// <summary>
    /// Checks the settings agree with each other and with the registry client settings.
    /// </summary>
    /// <param name="registryBaseUrl">Configured <c>Registry:BaseUrl</c>, if any.</param>
    /// <exception cref="InvalidOperationException">When the policy source is missing, unknown, or contradicted.</exception>
    public void Validate(string? registryBaseUrl)
    {
        var registryConfigured = !string.IsNullOrWhiteSpace(registryBaseUrl);
        var problem = Policy switch
        {
            null or "" => $"{SectionName}:{nameof(Policy)} is required: set '{RegistryPolicy}' (AI Registry) or '{FilePolicy}' (static policy file).",
            RegistryPolicy when !registryConfigured => $"{SectionName}:{nameof(Policy)} is '{RegistryPolicy}' but Registry:BaseUrl is not set.",
            RegistryPolicy when PolicyFile is not null => $"{SectionName}:{nameof(PolicyFile)} is set but {nameof(Policy)} is '{RegistryPolicy}'.",
            FilePolicy when string.IsNullOrWhiteSpace(PolicyFile) => $"{SectionName}:{nameof(PolicyFile)} is required with {nameof(Policy)}: '{FilePolicy}'.",
            FilePolicy when registryConfigured => $"{SectionName}:{nameof(Policy)} is '{FilePolicy}' but Registry:BaseUrl is set; remove one so the policy source is unambiguous.",
            RegistryPolicy or FilePolicy => null,
            _ => $"{SectionName}:{nameof(Policy)} '{Policy}' is not '{RegistryPolicy}' or '{FilePolicy}'.",
        };
        if (problem is not null) throw new InvalidOperationException(problem);
    }

    /// <summary>
    /// Returns the integrations as reported in the effective-controls report.
    /// </summary>
    /// <returns>Integration name to choice.</returns>
    public IReadOnlyDictionary<string, string> Describe() => new Dictionary<string, string> { ["policy"] = Policy ?? "unset" };
}
