using Registry.Domain.Vendors;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Vendors;

/// <summary>
/// Security audit 2026-11, finding 9 (partly): an active agreement that gates regulated data must point at the
/// executed document, so it cannot be recorded on say-so alone.
/// </summary>
public sealed class VendorAgreementTests
{
    /// <summary>An active BAA without a document reference is refused; a draft one, or one with a reference, is not.</summary>
    [Fact]
    public void ActiveRegulatedAgreement_RequiresDocumentReference()
    {
        var fixture = new AgentFixture("hipaa:phi:baa");
        var today = DateOnly.FromDateTime(fixture.Now.UtcDateTime);
        var terms = new AgreementTerms("baa", AgreementStatus.Active, today, null, " ");

        Assertions.ViolatesRule("vendor.document_reference_required", () => fixture.Vendor.UpsertAgreement(terms, fixture.Compliance, fixture.Now));
        Assert.True(fixture.Vendor.UpsertAgreement(terms with { Status = AgreementStatus.Draft }, fixture.Compliance, fixture.Now));
        Assert.True(fixture.Vendor.UpsertAgreement(terms with { DocumentReference = "BAA-2026-01" }, fixture.Compliance, fixture.Now));
    }
}
