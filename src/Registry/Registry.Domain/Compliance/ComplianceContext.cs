namespace Registry.Domain.Compliance;

/// <summary>
/// The composed, read-only rule set derived from all active compliance profiles. Every domain decision that depends on
/// regulation (known categories, required vendor agreements, approval counts, retention) is answered here, so domain code
/// never names a specific regulation.
/// </summary>
public sealed class ComplianceContext
{
    private readonly IReadOnlyDictionary<int, IReadOnlyDictionary<string, string>> _tierFloors;
    private readonly IReadOnlyDictionary<int, TierRequirements> _tierRequirements;
    private readonly IReadOnlyDictionary<int, ApprovalRequirement> _approvals;

    /// <summary>
    /// Creates the context. Use <see cref="ComplianceComposer.Compose"/> rather than calling this directly.
    /// </summary>
    /// <param name="profiles">The active profiles.</param>
    /// <param name="categories">Merged sensitive data categories.</param>
    /// <param name="dataClasses">Merged data classes.</param>
    /// <param name="personas">Union of personas.</param>
    /// <param name="agreementTypes">Union of vendor agreement types.</param>
    /// <param name="retention">Effective retention.</param>
    /// <param name="approvals">Approval requirement per risk tier.</param>
    /// <param name="detectors">Composed detector rules by pack.</param>
    /// <param name="breakGlass">Merged break-glass constraints.</param>
    /// <param name="auditRequiredFields">Union of required audit fields.</param>
    /// <param name="assuranceRequirements">Minimum persona assurance per regulated category.</param>
    /// <param name="riskAxes">Composed risk axis scoring.</param>
    /// <param name="tierFloors">Composed control floors per tier.</param>
    /// <param name="lifecycle">Composed lifecycle timings.</param>
    /// <param name="tierRequirements">Composed write approval and session limits per tier.</param>
    internal ComplianceContext(
        IReadOnlyList<ComplianceProfile> profiles,
        IReadOnlyDictionary<string, DataCategory> categories,
        IReadOnlyDictionary<string, DataClass> dataClasses,
        IReadOnlySet<string> personas,
        IReadOnlyDictionary<string, VendorAgreementType> agreementTypes,
        EffectiveRetention retention,
        IReadOnlyDictionary<int, ApprovalRequirement> approvals,
        IReadOnlyDictionary<string, DetectorRule> detectors,
        BreakGlassPolicy? breakGlass,
        IReadOnlySet<string> auditRequiredFields,
        IReadOnlyDictionary<string, AssuranceLevels>? assuranceRequirements = null,
        RiskAxisRules? riskAxes = null,
        IReadOnlyDictionary<int, IReadOnlyDictionary<string, string>>? tierFloors = null,
        LifecycleRules? lifecycle = null,
        IReadOnlyDictionary<int, TierRequirements>? tierRequirements = null)
    {
        _tierRequirements = tierRequirements ?? new Dictionary<int, TierRequirements>();
        Lifecycle = lifecycle ?? LifecycleRules.Default;
        _tierFloors = tierFloors ?? new Dictionary<int, IReadOnlyDictionary<string, string>>();
        AssuranceRequirements = assuranceRequirements ?? new Dictionary<string, AssuranceLevels>();
        RiskAxes = riskAxes ?? RiskAxisRules.Default;
        Profiles = profiles;
        Categories = categories;
        DataClasses = dataClasses;
        Personas = personas;
        AgreementTypes = agreementTypes;
        Retention = retention;
        _approvals = approvals;
        DetectorRules = detectors;
        Detectors = detectors.ToDictionary(d => d.Key, d => d.Value.Mode);
        BreakGlass = breakGlass;
        AuditRequiredFields = auditRequiredFields;
    }

    /// <summary>The active profiles, in activation order.</summary>
    public IReadOnlyList<ComplianceProfile> Profiles { get; }

    /// <summary>Sensitive data categories keyed by id.</summary>
    public IReadOnlyDictionary<string, DataCategory> Categories { get; }

    /// <summary>Data classes keyed by id.</summary>
    public IReadOnlyDictionary<string, DataClass> DataClasses { get; }

    /// <summary>Recognized subject personas.</summary>
    public IReadOnlySet<string> Personas { get; }

    /// <summary>Minimum persona assurance per regulated category, composed strictest-wins (ADR-0012).</summary>
    public IReadOnlyDictionary<string, AssuranceLevels> AssuranceRequirements { get; }

    /// <summary>Risk axis scoring, composed strictest-wins over the platform defaults (ADR-0012).</summary>
    public RiskAxisRules RiskAxes { get; }

    /// <summary>Lifecycle timings, composed shortest-wins over the platform defaults (ADR-0012 decision 7).</summary>
    public LifecycleRules Lifecycle { get; }

    /// <summary>
    /// Returns the control floors for a risk tier (ADR-0012 decision 6), composed across profiles and lower tiers.
    /// </summary>
    /// <param name="tier">Risk tier.</param>
    /// <returns>Control id to lowest mode; empty when no profile sets floors up to that tier.</returns>
    public IReadOnlyDictionary<string, string> FloorsForTier(int tier) =>
        _tierFloors.TryGetValue(tier, out var floors) ? floors : new Dictionary<string, string>();

    /// <summary>
    /// Returns the write approval and session limit for a risk tier (ADR-0012 decision 6), composed across profiles and
    /// lower tiers.
    /// </summary>
    /// <param name="tier">Risk tier.</param>
    /// <returns>The requirements; <see cref="TierRequirements.None"/> when no profile sets any up to that tier.</returns>
    public TierRequirements RequirementsForTier(int tier) => _tierRequirements.GetValueOrDefault(tier) ?? TierRequirements.None;

    /// <summary>Vendor agreement types keyed by id.</summary>
    public IReadOnlyDictionary<string, VendorAgreementType> AgreementTypes { get; }

    /// <summary>Effective audit retention.</summary>
    public EffectiveRetention Retention { get; }

    /// <summary>Detector packs the gateway must run, with their strictest default mode.</summary>
    public IReadOnlyDictionary<string, InspectionMode> Detectors { get; }

    /// <summary>Composed detector rules (mode and finding-to-data-class mappings) by pack.</summary>
    public IReadOnlyDictionary<string, DetectorRule> DetectorRules { get; }

    /// <summary>Effective break-glass constraints, or <c>null</c> when no profile defines them.</summary>
    public BreakGlassPolicy? BreakGlass { get; }

    /// <summary>Fields every gateway audit event must carry.</summary>
    public IReadOnlySet<string> AuditRequiredFields { get; }

    /// <summary>
    /// Returns whether a category id is defined by an active profile.
    /// </summary>
    /// <param name="categoryId">Category identifier.</param>
    /// <returns><c>true</c> when the category is known.</returns>
    public bool IsKnownCategory(string categoryId) => Categories.ContainsKey(categoryId);

    /// <summary>
    /// Returns whether a category is regulated under any active profile.
    /// </summary>
    /// <param name="categoryId">Category identifier.</param>
    /// <returns><c>true</c> when the category is known and regulated.</returns>
    public bool IsRegulated(string categoryId) => Categories.TryGetValue(categoryId, out var c) && c.Regulated;

    /// <summary>
    /// Returns whether a data class belongs to a category that is regulated under any active profile.
    /// </summary>
    /// <param name="dataClassId">Data class identifier.</param>
    /// <returns><c>true</c> when the data class is known and its category is regulated.</returns>
    public bool IsRegulatedDataClass(string dataClassId) =>
        DataClasses.TryGetValue(dataClassId, out var dataClass) && dataClass.Category is { } category && IsRegulated(category);

    /// <summary>
    /// Returns whether an agreement type id is defined by an active profile.
    /// </summary>
    /// <param name="agreementTypeId">Agreement type identifier.</param>
    /// <returns><c>true</c> when the agreement type is known.</returns>
    public bool IsKnownAgreementType(string agreementTypeId) => AgreementTypes.ContainsKey(agreementTypeId);

    /// <summary>
    /// Returns the vendor agreement types required for every vendor of an agent touching the given categories.
    /// </summary>
    /// <param name="categoryIds">The agent's sensitive data categories.</param>
    /// <returns>Distinct agreement type ids, sorted.</returns>
    public IReadOnlyList<string> RequiredAgreementsFor(IEnumerable<string> categoryIds) =>
        categoryIds
            .Where(Categories.ContainsKey)
            .SelectMany(id => Categories[id].RequiredVendorAgreements)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Returns the approvals required to approve an agent at the given risk tier.
    /// </summary>
    /// <param name="tier">Risk tier 1-4.</param>
    /// <returns>The composed requirement, or <see cref="ApprovalRequirement.None"/> when no profile sets one.</returns>
    public ApprovalRequirement ApprovalRequirementFor(int tier) =>
        _approvals.TryGetValue(tier, out var requirement) ? requirement : ApprovalRequirement.None;
}
