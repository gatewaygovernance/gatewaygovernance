using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Domain.Vendors;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application.Import;

/// <summary>
/// Upserts vendors and their agreements from an import document.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="lookup">Natural-key indexes.</param>
/// <param name="compliance">Composed compliance rules (agreement types).</param>
/// <param name="now">Import time.</param>
internal sealed class VendorImporter(RegistryDbContext db, ImportLookup lookup, ComplianceContext compliance, DateTimeOffset now)
{
    /// <summary>
    /// Creates or updates a vendor matched by name, then upserts each agreement by type and effective date.
    /// Agreements absent from the document are left untouched.
    /// </summary>
    /// <param name="item">Imported vendor.</param>
    /// <returns>The outcome.</returns>
    public ImportOutcome Apply(VendorImport item)
    {
        var created = !lookup.VendorsByName.TryGetValue(item.Name.Trim(), out var vendor);
        if (vendor is null)
        {
            vendor = new Vendor(item.Name, now);
            db.Vendors.Add(vendor);
            lookup.VendorsByName[vendor.Name] = vendor;
        }

        var changed = false;
        foreach (var agreement in item.Agreements)
        {
            changed |= vendor.UpsertAgreement(ToTerms(agreement), compliance, now);
        }

        return created ? ImportOutcome.Created : ImportSection.FromChange(changed);
    }

    /// <summary>
    /// Parses an imported agreement into domain terms.
    /// </summary>
    private static AgreementTerms ToTerms(AgreementImport agreement) => new(
        agreement.Type.Trim(),
        EnumText.Parse<AgreementStatus>(agreement.Status, "status"),
        ImportSection.ParseDate(agreement.EffectiveDate, "effectiveDate"),
        string.IsNullOrWhiteSpace(agreement.ExpiryDate) ? null : ImportSection.ParseDate(agreement.ExpiryDate, "expiryDate"),
        agreement.DocumentReference);
}
