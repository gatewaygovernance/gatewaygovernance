namespace Platform.Controls.Catalog;

/// <summary>
/// Every control and built-in protection, with its NIST SP 800-53 references and former ids. The reasons for each
/// match are in <c>docs/security/control-mapping.md</c>.
/// </summary>
public static class ControlCatalog
{
    /// <summary>The switchable controls.</summary>
    public static IReadOnlyList<CatalogEntry> Controls { get; } =
    [
        new(ControlKeys.TokenScopes, ControlFit.Partial, ["AC-3", "AC-6", "IA-13(3)"], ["EB-02"]),
        new(ControlKeys.PersonaAssurance, ControlFit.Partial, ["IA-2", "IA-8", "IA-12", "IA-13"], ["AS-01"]),
        new(ControlKeys.SessionLimit, ControlFit.Exact, ["IA-11", "AC-12"], ["PL-10"]),
        new(ControlKeys.WorkloadIdentity, ControlFit.Partial, ["IA-9", "IA-5"], ["PL-02"]),
        new(ControlKeys.AdminMfa, ControlFit.Exact, ["IA-2(1)", "IA-2(2)"], ["SP-07"]),
        new(ControlKeys.TokenClaimScreening, ControlFit.Partial, ["AC-4(15)", "SI-10"], ["HI-05"]),
        new(ControlKeys.ContractAuthorization, ControlFit.Exact, ["AC-3", "AC-6"], ["MG-02", "LG-06"]),
        new(ControlKeys.ManifestPinning, ControlFit.Exact, ["SI-7", "SI-7(1)", "CM-3"], ["PL-01"]),
        new(ControlKeys.WriteApproval, ControlFit.Broad, ["AC-3(2)", "AC-3"], ["PL-09"]),
        new(ControlKeys.BackendMutualTls, ControlFit.Exact, ["IA-9", "SC-8(1)"], ["MG-01"]),
        new(ControlKeys.ToolMetadata, ControlFit.Partial, ["AC-16", "SA-4(9)"], ["MS-03"]),
        new(ControlKeys.ManifestSignature, ControlFit.Partial, ["CM-14", "SI-7(15)", "SR-4(3)"], ["MG-F08"]),
        new(ControlKeys.ApprovedServerStack, ControlFit.Partial, ["CM-7(5)", "CM-2", "SA-22"], ["MS-16"]),
        new(ControlKeys.DataModelFit, ControlFit.Exact, ["AC-4", "AC-4(8)", "SA-9"], ["PL-07"]),
        new(ControlKeys.ProviderHostedFeatures, ControlFit.Exact, ["CM-7", "AC-20", "SA-9"], ["PL-08"]),
        new(ControlKeys.UninspectableContent, ControlFit.Exact, ["SI-10(5)", "AC-4(8)"], ["PL-06"]),
        new(ControlKeys.Budgets, ControlFit.Partial, ["SC-6", "SC-5"], ["LG-04"]),
        new(ControlKeys.RateLimits, ControlFit.Partial, ["SC-5", "SC-5(2)", "SC-6"], ["MG-05", "PL-03"]),
        new(ControlKeys.PromptInspection, ControlFit.Partial, ["SI-10", "AC-4(8)", "SC-7(10)"], ["PL-04"]),
        new(ControlKeys.CompletionInspection, ControlFit.Partial, ["SI-15", "AC-4(8)", "SC-7(10)"], ["PL-05"]),
        new(ControlKeys.ResultInspection, ControlFit.Partial, ["SI-15", "SI-10", "AC-4(8)"], ["MG-06"]),
        new(ControlKeys.ContentSafety, ControlFit.Broad, ["SI-15"], ["PL-11"]),
        new(ControlKeys.NonProductionData, ControlFit.Partial, ["SA-3(2)", "SI-12(2)", "PM-25"], ["ID-01"]),
        new(ControlKeys.AgentClass, ControlFit.Broad, ["AC-2", "AC-16"], ["ID-04"]),
        new(ControlKeys.ClassLimits, ControlFit.Partial, ["AC-6", "AC-2(11)"], ["ID-06"]),
        new(ControlKeys.DirectoryReconciliation, ControlFit.Exact, ["AC-2(3)", "CA-7"], ["LC-04"]),
        new(ControlKeys.PipelineOnlyConfig, ControlFit.Exact, ["CM-5", "CM-3", "CM-5(1)"], ["MG-08"]),
        new(ControlKeys.ApprovedAgentStack, ControlFit.Partial, ["CM-7(5)", "CM-2", "SA-22"], ["AR-01"]),
    ];

    /// <summary>The built-in protections profiles cite; they cannot be switched, required or given a floor.</summary>
    public static IReadOnlyList<CatalogEntry> Protections { get; } =
    [
        new(ProtectionKeys.AgentEnforcementLevels, ControlFit.Partial, ["AC-2(3)"], ["MG-04"]),
        new(ProtectionKeys.CallAudit, ControlFit.Exact, ["AU-12"], ["MG-07"]),
        new(ProtectionKeys.CredentialProtection, ControlFit.Partial, ["IA-5"], ["MG-09"]),
        new(ProtectionKeys.SessionBinding, ControlFit.Exact, ["SC-23"], ["MG-10"]),
        new(ProtectionKeys.IdentityAttestation, ControlFit.Partial, ["IA-4"], ["RG-01"]),
        new(ProtectionKeys.RegistryAuditTrail, ControlFit.Exact, ["AU-9"], ["RG-03"]),
        new(ProtectionKeys.RegistryAuditRetention, ControlFit.Exact, ["AU-11"], ["RG-04"]),
    ];

    private static readonly Dictionary<string, CatalogEntry> ByKey =
        Controls.Concat(Protections).ToDictionary(e => e.Key, StringComparer.Ordinal);

    private static readonly Dictionary<string, string> KeyByFormerId =
        Controls.Concat(Protections).SelectMany(e => e.FormerIds, (entry, id) => (entry.Key, id)).ToDictionary(p => p.id, p => p.Key, StringComparer.Ordinal);

    /// <summary>
    /// Returns an entry by its key.
    /// </summary>
    /// <param name="key">Current key.</param>
    /// <returns>The entry, or <c>null</c> when the key is not in the catalog.</returns>
    public static CatalogEntry? Find(string key) => ByKey.GetValueOrDefault(key);

    /// <summary>
    /// Returns whether an id names a switchable control, by its key or a former id.
    /// </summary>
    /// <param name="id">Key or former id.</param>
    /// <returns><c>true</c> for a switchable control.</returns>
    public static bool IsControl(string id) => Controls.Any(e => e.Key == Canonical(id));

    /// <summary>
    /// Returns whether an id is a former id, which still works but should be replaced.
    /// </summary>
    /// <param name="id">Key or former id.</param>
    /// <returns><c>true</c> for a former id.</returns>
    public static bool IsFormer(string id) => KeyByFormerId.ContainsKey(id);

    /// <summary>
    /// Returns the current key for an id.
    /// </summary>
    /// <param name="id">Key or former id.</param>
    /// <returns>The current key; an unknown id is returned unchanged.</returns>
    public static string Canonical(string id) => KeyByFormerId.GetValueOrDefault(id, id);
}
