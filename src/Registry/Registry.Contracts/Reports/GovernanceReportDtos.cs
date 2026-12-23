namespace Registry.Contracts.Reports;

/// <summary>Onboarding time for one MCP server (MG-O03: at most one hour from merge to active).</summary>
/// <param name="ServerKey">Server key.</param>
/// <param name="MergedAt">Registration merge time.</param>
/// <param name="ActivatedAt">Activation time.</param>
/// <param name="ElapsedMinutes">Minutes from merge to activation.</param>
/// <param name="WithinSlo">Whether the 60-minute objective was met.</param>
public sealed record OnboardingSlaEntry(string ServerKey, DateTimeOffset MergedAt, DateTimeOffset ActivatedAt, double ElapsedMinutes, bool WithinSlo);

/// <summary>Onboarding SLA report.</summary>
/// <param name="ObjectiveMinutes">Objective (60).</param>
/// <param name="Servers">Measured servers.</param>
/// <param name="WithinSloPercent">Share of servers meeting the objective.</param>
public sealed record OnboardingSlaReport(int ObjectiveMinutes, IReadOnlyList<OnboardingSlaEntry> Servers, double WithinSloPercent);

/// <summary>Evidence for one compliance profile.</summary>
/// <param name="ProfileId">Profile id.</param>
/// <param name="ProfileName">Profile name.</param>
/// <param name="ProfileVersion">Profile version.</param>
/// <param name="ControlCitations">Control key to citations.</param>
/// <param name="RegulatedCategories">Regulated categories the profile defines.</param>
public sealed record ProfileEvidence(
    string ProfileId,
    string ProfileName,
    int ProfileVersion,
    IReadOnlyDictionary<string, IReadOnlyList<string>> ControlCitations,
    IReadOnlyList<string> RegulatedCategories);

/// <summary>Access to a regulated category through enforceable contracts.</summary>
/// <param name="Category">Category id.</param>
/// <param name="AgentsRegistered">Non-retired agents declaring the category.</param>
/// <param name="AgentsWithEnforceableGrants">Agents whose enforceable contract grants a tool touching the category.</param>
/// <param name="Servers">Active servers whose tools touch the category.</param>
/// <param name="PassthroughExceptions">Servers in the category running passthrough under an exception.</param>
public sealed record CategoryAccessEvidence(
    string Category,
    int AgentsRegistered,
    int AgentsWithEnforceableGrants,
    int Servers,
    int PassthroughExceptions);

/// <summary>The NIST SP 800-53 Rev. 5 controls one of our controls relates to.</summary>
/// <param name="References">Control ids, primary first.</param>
/// <param name="Fit">How closely it matches the primary one: <c>exact</c>, <c>partial</c> or <c>broad</c>.</param>
public sealed record ControlReference(IReadOnlyList<string> References, string Fit);

/// <summary>Compliance evidence report across the active profiles.</summary>
/// <param name="GeneratedAt">Generation time.</param>
/// <param name="Profiles">Per-profile evidence.</param>
/// <param name="RetentionMinimumYears">Effective audit retention minimum.</param>
/// <param name="RetentionImmutable">Whether WORM storage is required.</param>
/// <param name="DetectorPacks">Detector packs and default modes the gateway must run.</param>
/// <param name="CategoryAccess">Regulated-category access evidence.</param>
/// <param name="AuditChainIntact">Result of the audit hash-chain verification.</param>
/// <param name="ControlReferences">NIST SP 800-53 references of every cited control, by control key.</param>
public sealed record ComplianceEvidenceReport(
    DateTimeOffset GeneratedAt,
    IReadOnlyList<ProfileEvidence> Profiles,
    int RetentionMinimumYears,
    bool RetentionImmutable,
    IReadOnlyDictionary<string, string> DetectorPacks,
    IReadOnlyList<CategoryAccessEvidence> CategoryAccess,
    bool AuditChainIntact,
    IReadOnlyDictionary<string, ControlReference> ControlReferences);
