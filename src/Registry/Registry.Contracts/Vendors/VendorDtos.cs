namespace Registry.Contracts.Vendors;

/// <summary>Contractual status of a vendor agreement.</summary>
public enum AgreementStatus
{
    /// <summary>Not yet in force.</summary>
    Draft,

    /// <summary>In force between its effective and expiry dates.</summary>
    Active,

    /// <summary>Ended early.</summary>
    Terminated,
}

/// <summary>Request body to create or rename a vendor.</summary>
/// <param name="Name">Unique vendor name.</param>
public sealed record VendorRequest(string Name);

/// <summary>Request body to add or update a vendor agreement (keyed by type and effective date).</summary>
/// <param name="AgreementType">Agreement type id from the active compliance profiles.</param>
/// <param name="Status">Contractual status.</param>
/// <param name="EffectiveDate">First day in force.</param>
/// <param name="ExpiryDate">Last day in force, or <c>null</c>.</param>
/// <param name="DocumentReference">Pointer to the executed document.</param>
public sealed record VendorAgreementDto(
    string AgreementType,
    AgreementStatus Status,
    DateOnly EffectiveDate,
    DateOnly? ExpiryDate,
    string? DocumentReference);

/// <summary>A vendor as returned by the API.</summary>
/// <param name="Id">Vendor id.</param>
/// <param name="Name">Vendor name.</param>
/// <param name="Agreements">Agreements held.</param>
/// <param name="UpdatedAt">Last change time.</param>
public sealed record VendorResponse(Guid Id, string Name, IReadOnlyList<VendorAgreementDto> Agreements, DateTimeOffset UpdatedAt);
