namespace Registry.Contracts.Reports;

/// <summary>A labelled count in a report breakdown.</summary>
/// <param name="Key">Grouping key (state, id or category).</param>
/// <param name="Label">Display label.</param>
/// <param name="Count">Number of agents.</param>
public sealed record CountDto(string Key, string Label, int Count);

/// <summary>Agent counts for one business theme, direct and rolled up through descendant themes.</summary>
/// <param name="ThemeId">Theme id.</param>
/// <param name="Name">Theme name.</param>
/// <param name="ParentThemeId">Parent theme.</param>
/// <param name="DirectCount">Agents assigned directly to the theme.</param>
/// <param name="RolledUpCount">Agents assigned to the theme or any descendant.</param>
public sealed record ThemeCountDto(Guid ThemeId, string Name, Guid? ParentThemeId, int DirectCount, int RolledUpCount);

/// <summary>Registry inventory summary (RG-F04, RG-F05). Retired agents are excluded except in the state breakdown.</summary>
/// <param name="TotalAgents">All registered agents, including retired.</param>
/// <param name="RegulatedDataAgents">Non-retired agents touching a regulated category.</param>
/// <param name="ByLifecycleState">Counts per lifecycle state.</param>
/// <param name="BySponsor">Counts per sponsor.</param>
/// <param name="ByTheme">Counts per business theme with roll-ups.</param>
/// <param name="BySensitiveCategory">Counts per sensitive data category.</param>
/// <param name="ActiveProfiles">Active compliance profile ids.</param>
public sealed record SummaryReport(
    int TotalAgents,
    int RegulatedDataAgents,
    IReadOnlyList<CountDto> ByLifecycleState,
    IReadOnlyList<CountDto> BySponsor,
    IReadOnlyList<ThemeCountDto> ByTheme,
    IReadOnlyList<CountDto> BySensitiveCategory,
    IReadOnlyList<string> ActiveProfiles);

/// <summary>Outstanding requirement for one agent to reach the next lifecycle state.</summary>
/// <param name="AgentId">Agent id.</param>
/// <param name="ExternalKey">External key.</param>
/// <param name="Name">Agent name.</param>
/// <param name="LifecycleState">Current state.</param>
/// <param name="NextState">State the blockers apply to.</param>
/// <param name="Blockers">Violation codes and messages blocking the next transition.</param>
public sealed record AgentReadinessDto(
    Guid AgentId,
    string ExternalKey,
    string Name,
    string LifecycleState,
    string NextState,
    IReadOnlyList<BlockerDto> Blockers);

/// <summary>A single blocker.</summary>
/// <param name="Code">Violation code.</param>
/// <param name="Message">Explanation.</param>
public sealed record BlockerDto(string Code, string Message);

/// <summary>Registration-campaign completeness (RG-A01): which agents are blocked from approval or activation, and why.</summary>
/// <param name="TotalAgents">Non-retired agents.</param>
/// <param name="ReadyCount">Agents with no blockers for their next state (or already active).</param>
/// <param name="Agents">Agents with at least one blocker.</param>
public sealed record CompletenessReport(int TotalAgents, int ReadyCount, IReadOnlyList<AgentReadinessDto> Agents);

/// <summary>A vendor agreement expiring within the requested window.</summary>
/// <param name="VendorId">Vendor id.</param>
/// <param name="VendorName">Vendor name.</param>
/// <param name="AgreementType">Agreement type.</param>
/// <param name="ExpiryDate">Expiry date.</param>
/// <param name="DaysRemaining">Days until expiry.</param>
public sealed record ExpiringAgreementDto(Guid VendorId, string VendorName, string AgreementType, DateOnly ExpiryDate, int DaysRemaining);
