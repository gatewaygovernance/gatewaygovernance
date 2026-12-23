using System.Text.RegularExpressions;
using Registry.Domain.Catalog;
using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Domain.Vendors;

namespace Registry.Domain.Models;

/// <summary>
/// Whether a model may be routed to.
/// </summary>
public enum ModelStatus
{
    /// <summary>May be routed to.</summary>
    Approved,

    /// <summary>Kept for existing agents only; not routed to.</summary>
    Restricted,

    /// <summary>Never routed to.</summary>
    Retired,
}

/// <summary>
/// The editable description of a model.
/// </summary>
/// <param name="VendorId">Vendor providing the model.</param>
/// <param name="ModelId">Provider's model identifier (matches <c>ModelUsed.ModelId</c> on agents).</param>
/// <param name="Versions">Approved versions.</param>
/// <param name="DataClasses">Data classes the model may receive.</param>
/// <param name="RetentionDays">How long the provider retains prompts and outputs; <c>0</c> for none.</param>
/// <param name="TrainingOptOut">Whether the provider does not train on submitted data.</param>
/// <param name="OptOutEvidence">Link to the opt-out evidence.</param>
/// <param name="Status">Routing status.</param>
public sealed record AiModelDefinition(
    Guid VendorId, string ModelId, IReadOnlyList<string> Versions, IReadOnlyList<string> DataClasses, int? RetentionDays, bool TrainingOptOut, string? OptOutEvidence, ModelStatus Status);

/// <summary>
/// An approved model in the registry's model catalog (LG-02, contract-authorization, LG-09, ADR-0016 decision 5). It may receive a data
/// class only when its vendor holds the agreements that class's category requires, the same rule that applies to agent
/// vendors.
/// </summary>
public sealed partial class AiModel : IAuditable
{
    private AiModel()
    {
    }

    /// <summary>Record id.</summary>
    public Guid Id { get; private set; }

    /// <summary>Catalog key (lower-case slug).</summary>
    public string Key { get; private set; } = string.Empty;

    /// <summary>Vendor.</summary>
    public Guid VendorId { get; private set; }

    /// <summary>Provider's model id.</summary>
    public string ModelId { get; private set; } = string.Empty;

    /// <summary>Approved versions.</summary>
    public List<string> Versions { get; private set; } = [];

    /// <summary>Data classes the model may receive, sorted.</summary>
    public List<string> DataClasses { get; private set; } = [];

    /// <summary>Provider retention in days.</summary>
    public int? RetentionDays { get; private set; }

    /// <summary>Whether the provider does not train on submitted data.</summary>
    public bool TrainingOptOut { get; private set; }

    /// <summary>Opt-out evidence link.</summary>
    public string? OptOutEvidence { get; private set; }

    /// <summary>Routing status.</summary>
    public ModelStatus Status { get; private set; }

    /// <summary>Last change.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Creates a model.
    /// </summary>
    /// <param name="key">Catalog key.</param>
    /// <param name="definition">Details.</param>
    /// <param name="vendor">The vendor (agreements are checked).</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The model.</returns>
    public static AiModel Create(string key, AiModelDefinition definition, Vendor vendor, ComplianceContext compliance, DateTimeOffset now)
    {
        var normalizedKey = Guard.NotBlank(key, "key");
        if (!KeyPattern().IsMatch(normalizedKey)) throw new DomainRuleException("model.key_invalid", $"Model key '{normalizedKey}' must match {KeyPattern()}.");
        var model = new AiModel { Id = Guid.NewGuid(), Key = normalizedKey };
        model.Apply(definition, vendor, compliance, now);
        return model;
    }

    /// <summary>
    /// Replaces the model's details.
    /// </summary>
    /// <param name="definition">Details.</param>
    /// <param name="vendor">The vendor.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <param name="now">Current time.</param>
    public void Update(AiModelDefinition definition, Vendor vendor, ComplianceContext compliance, DateTimeOffset now) => Apply(definition, vendor, compliance, now);

    /// <summary>
    /// Returns why the vendor cannot receive the model's data classes today: an agreement a category requires is not in
    /// force.
    /// </summary>
    /// <param name="vendor">The vendor.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <param name="today">Evaluation day.</param>
    /// <returns>Violations; empty when every class is covered.</returns>
    public IReadOnlyList<GuardViolation> AgreementGaps(Vendor vendor, ComplianceContext compliance, DateOnly today) => Gaps(DataClasses, vendor, compliance, today);

    /// <inheritdoc />
    public object ToAuditSnapshot() => new { Id, Key, VendorId, ModelId, Versions, DataClasses, RetentionDays, TrainingOptOut, OptOutEvidence, Status };

    /// <summary>
    /// Validates and assigns the definition.
    /// </summary>
    private void Apply(AiModelDefinition definition, Vendor vendor, ComplianceContext compliance, DateTimeOffset now)
    {
        if (vendor.Id != definition.VendorId) throw new DomainRuleException("model.vendor_mismatch", "The vendor does not match the definition.");
        var classes = CapabilityRules.DataClasses(Key, definition.DataClasses, compliance);
        DomainRuleException.ThrowIfAny(Gaps(classes, vendor, compliance, DateOnly.FromDateTime(now.UtcDateTime)));
        if (definition.RetentionDays is < 0) throw new DomainRuleException("model.retention_invalid", "Retention days cannot be negative.");

        VendorId = definition.VendorId;
        ModelId = Guard.NotBlank(definition.ModelId, "modelId");
        Versions = TextSets.Normalize(definition.Versions);
        DataClasses = classes;
        RetentionDays = definition.RetentionDays;
        TrainingOptOut = definition.TrainingOptOut;
        OptOutEvidence = Guard.Optional(definition.OptOutEvidence);
        Status = definition.Status;
        UpdatedAt = now;
    }

    /// <summary>
    /// Returns the agreements missing for a set of data classes.
    /// </summary>
    private static IReadOnlyList<GuardViolation> Gaps(IEnumerable<string> classes, Vendor vendor, ComplianceContext compliance, DateOnly today)
    {
        var categories = classes.Select(c => compliance.DataClasses.TryGetValue(c, out var d) ? d.Category : null).OfType<string>().Distinct();
        return compliance.RequiredAgreementsFor(categories)
            .Where(type => !vendor.HasAgreementInForce(type, today))
            .Select(type => new GuardViolation("model.agreement_missing", $"Vendor '{vendor.Name}' has no in-force '{type}' agreement, required for the model's data classes."))
            .ToList();
    }

    /// <summary>Model keys: lower-case slug, 2-80 characters.</summary>
    [GeneratedRegex("^[a-z0-9][a-z0-9.-]{1,79}$")]
    private static partial Regex KeyPattern();
}
