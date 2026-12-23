using Registry.Contracts.Vendors;
using Registry.Domain.Vendors;
using DomainStatus = Registry.Domain.Vendors.AgreementStatus;

namespace Registry.Api.Mapping;

/// <summary>
/// Maps vendors and agreements between the API contracts and the domain.
/// </summary>
public static class VendorMapper
{
    /// <summary>
    /// Maps a vendor and its agreements to the response.
    /// </summary>
    /// <param name="vendor">Domain vendor.</param>
    /// <returns>The API response.</returns>
    public static VendorResponse ToResponse(this Vendor vendor) => new(
        vendor.Id,
        vendor.Name,
        vendor.Agreements
            .OrderBy(a => a.AgreementType)
            .ThenBy(a => a.EffectiveDate)
            .Select(a => new VendorAgreementDto(
                a.AgreementType,
                EnumMapper.Map<Contracts.Vendors.AgreementStatus>(a.Status),
                a.EffectiveDate,
                a.ExpiryDate,
                a.DocumentReference))
            .ToList(),
        vendor.UpdatedAt);

    /// <summary>
    /// Maps an agreement request to domain agreement terms.
    /// </summary>
    /// <param name="dto">Agreement request.</param>
    /// <returns>Domain terms.</returns>
    public static AgreementTerms ToTerms(this VendorAgreementDto dto) => new(
        dto.AgreementType,
        EnumMapper.Map<DomainStatus>(dto.Status),
        dto.EffectiveDate,
        dto.ExpiryDate,
        dto.DocumentReference);
}
