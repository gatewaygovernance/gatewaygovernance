using Registry.Domain.Common;
using Registry.Domain.Compliance;

namespace Registry.Domain.Vendors;

/// <summary>
/// A third party that supplies models or connectors to agents, together with the agreements it holds.
/// Regulated categories require vendors to hold specific agreement types (e.g. a BAA under HIPAA).
/// </summary>
public sealed class Vendor : IAuditable
{
    private readonly List<VendorAgreement> _agreements = [];

    /// <summary>Required by EF Core for materialization.</summary>
    private Vendor()
    {
    }

    /// <summary>
    /// Creates a vendor with no agreements.
    /// </summary>
    /// <param name="name">Unique vendor name.</param>
    /// <param name="now">Current time.</param>
    public Vendor(string name, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        Name = Guard.NotBlank(name, "name");
        UpdatedAt = now;
    }

    /// <summary>Primary key.</summary>
    public Guid Id { get; private set; }

    /// <summary>Unique vendor name; natural key for bulk import.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Last time the vendor or any of its agreements changed.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Agreements held by the vendor.</summary>
    public IReadOnlyList<VendorAgreement> Agreements => _agreements;

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Renames the vendor.
    /// </summary>
    /// <param name="name">New unique name.</param>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when the name changed.</returns>
    public bool Rename(string name, DateTimeOffset now)
    {
        var normalized = Guard.NotBlank(name, "name");
        if (normalized == Name) return false;

        Name = normalized;
        UpdatedAt = now;
        return true;
    }

    /// <summary>
    /// Adds an agreement, or updates the existing one with the same type and effective date.
    /// </summary>
    /// <param name="terms">Agreement details.</param>
    /// <param name="compliance">Active compliance rules; the agreement type must be defined there.</param>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when an agreement was added or changed.</returns>
    /// <exception cref="DomainRuleException">When the agreement type is unknown, the dates are invalid, or an active agreement a regulated category requires has no document reference.</exception>
    public bool UpsertAgreement(AgreementTerms terms, ComplianceContext compliance, DateTimeOffset now)
    {
        if (!compliance.IsKnownAgreementType(terms.AgreementType))
        {
            throw new DomainRuleException(
                "compliance.unknown_agreement_type",
                $"Agreement type '{terms.AgreementType}' is not defined by the active compliance profiles.");
        }

        if (terms.Status == AgreementStatus.Active && Guard.Optional(terms.DocumentReference) is null
            && compliance.RequiredAgreementsFor(compliance.Categories.Values.Where(c => c.Regulated).Select(c => c.Id)).Contains(terms.AgreementType, StringComparer.Ordinal))
        {
            throw new DomainRuleException(
                "vendor.document_reference_required",
                $"An active '{terms.AgreementType}' agreement gates regulated data, so it must reference the executed document.");
        }

        var existing = _agreements.FirstOrDefault(a => a.HasKeyOf(terms));
        bool changed;
        if (existing is null)
        {
            _agreements.Add(new VendorAgreement(Id, terms));
            changed = true;
        }
        else
        {
            changed = existing.Apply(terms);
        }

        if (changed) UpdatedAt = now;
        return changed;
    }

    /// <summary>
    /// Returns whether the vendor holds an in-force agreement of the given type on the given day.
    /// </summary>
    /// <param name="agreementType">Agreement type id.</param>
    /// <param name="day">Day to evaluate.</param>
    /// <returns><c>true</c> when at least one matching agreement is in force.</returns>
    public bool HasAgreementInForce(string agreementType, DateOnly day) =>
        _agreements.Any(a => a.AgreementType == agreementType && a.IsInForce(day));

    /// <inheritdoc />
    public object ToAuditSnapshot() => new
    {
        Id,
        Name,
        Agreements = _agreements.OrderBy(a => a.AgreementType).ThenBy(a => a.EffectiveDate).Select(a => a.ToAuditSnapshot()),
    };
}
