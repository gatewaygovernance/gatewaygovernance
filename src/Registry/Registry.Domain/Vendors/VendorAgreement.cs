using Registry.Domain.Common;

namespace Registry.Domain.Vendors;

/// <summary>
/// A contract or attestation a vendor holds (BAA, PCI AOC, DPA, ...). Owned by <see cref="Vendor"/>.
/// </summary>
public sealed class VendorAgreement
{
    /// <summary>Required by EF Core for materialization.</summary>
    private VendorAgreement()
    {
    }

    /// <summary>
    /// Creates an agreement for a vendor.
    /// </summary>
    /// <param name="vendorId">Owning vendor.</param>
    /// <param name="terms">Agreement details.</param>
    internal VendorAgreement(Guid vendorId, AgreementTerms terms)
    {
        Id = Guid.NewGuid();
        VendorId = vendorId;
        AgreementType = terms.AgreementType;
        EffectiveDate = terms.EffectiveDate;
        Apply(terms);
    }

    /// <summary>Primary key.</summary>
    public Guid Id { get; private set; }

    /// <summary>Owning vendor.</summary>
    public Guid VendorId { get; private set; }

    /// <summary>Agreement type id from the active compliance profiles.</summary>
    public string AgreementType { get; private set; } = string.Empty;

    /// <summary>Contractual status.</summary>
    public AgreementStatus Status { get; private set; }

    /// <summary>First day in force.</summary>
    public DateOnly EffectiveDate { get; private set; }

    /// <summary>Last day in force, or <c>null</c> when open-ended.</summary>
    public DateOnly? ExpiryDate { get; private set; }

    /// <summary>Pointer to the executed document.</summary>
    public string? DocumentReference { get; private set; }

    /// <summary>
    /// Returns whether the agreement is active and the given day falls inside its term.
    /// </summary>
    /// <param name="day">Day to evaluate.</param>
    /// <returns><c>true</c> when the agreement is in force on that day.</returns>
    public bool IsInForce(DateOnly day) =>
        Status == AgreementStatus.Active && EffectiveDate <= day && (ExpiryDate is null || day <= ExpiryDate);

    /// <summary>
    /// Returns whether this agreement has the given natural key (type + effective date).
    /// </summary>
    /// <param name="terms">Terms whose key to compare.</param>
    /// <returns><c>true</c> when the keys match.</returns>
    internal bool HasKeyOf(AgreementTerms terms) =>
        AgreementType == terms.AgreementType && EffectiveDate == terms.EffectiveDate;

    /// <summary>
    /// Updates the mutable terms (status, expiry, document reference).
    /// </summary>
    /// <param name="terms">New terms with the same natural key.</param>
    /// <returns><c>true</c> when any value changed.</returns>
    /// <exception cref="DomainRuleException">When the expiry precedes the effective date.</exception>
    internal bool Apply(AgreementTerms terms)
    {
        if (terms.ExpiryDate is { } expiry && expiry < EffectiveDate)
        {
            throw new DomainRuleException("vendor.agreement_dates_invalid", "An agreement cannot expire before it takes effect.");
        }

        var reference = Guard.Optional(terms.DocumentReference);
        var changed = Status != terms.Status || ExpiryDate != terms.ExpiryDate || DocumentReference != reference;
        Status = terms.Status;
        ExpiryDate = terms.ExpiryDate;
        DocumentReference = reference;
        return changed;
    }

    /// <summary>
    /// Builds the agreement's portion of the vendor audit snapshot.
    /// </summary>
    /// <returns>A serializable snapshot.</returns>
    internal object ToAuditSnapshot() => new { Id, AgreementType, Status, EffectiveDate, ExpiryDate, DocumentReference };
}
