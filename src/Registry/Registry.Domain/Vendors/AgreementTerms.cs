namespace Registry.Domain.Vendors;

/// <summary>
/// Input describing a vendor agreement. Agreements are identified by type and effective date.
/// </summary>
/// <param name="AgreementType">Agreement type id defined by an active compliance profile (e.g. <c>baa</c>).</param>
/// <param name="Status">Contractual status.</param>
/// <param name="EffectiveDate">First day the agreement is in force.</param>
/// <param name="ExpiryDate">Last day the agreement is in force, or <c>null</c> when open-ended.</param>
/// <param name="DocumentReference">Pointer to the executed document (contract system id, URL).</param>
public sealed record AgreementTerms(
    string AgreementType,
    AgreementStatus Status,
    DateOnly EffectiveDate,
    DateOnly? ExpiryDate,
    string? DocumentReference);
