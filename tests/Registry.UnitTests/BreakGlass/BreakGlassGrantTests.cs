using Registry.Domain.BreakGlass;
using Registry.Domain.Contracts;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.BreakGlass;

/// <summary>
/// Emergency access rules: profile-bounded duration and approvals, separation of duties, automatic expiry and mandatory
/// post-incident review.
/// </summary>
public sealed class BreakGlassGrantTests
{
    private readonly CatalogFixture _fixture = new();

    /// <summary>Two independent approvals (HIPAA profile) activate the grant for its duration.</summary>
    [Fact]
    public void Approvals_ActivateForDuration()
    {
        var grant = Request(60);

        grant.Approve("approver-1", _fixture.Compliance, _fixture.Now);
        Assert.Equal(BreakGlassStatus.Requested, grant.Status);
        grant.Approve("approver-2", _fixture.Compliance, _fixture.Now);

        Assert.True(grant.IsActiveAt(_fixture.Now.AddMinutes(59)));
        Assert.False(grant.IsActiveAt(_fixture.Now.AddMinutes(61)));
    }

    /// <summary>Durations beyond the profile maximum (HIPAA: 240 minutes) are rejected.</summary>
    [Fact]
    public void Duration_IsBoundedByProfile() =>
        Assertions.ViolatesRule("validation.durationMinutes_out_of_range", () => Request(241));

    /// <summary>The requester cannot approve, and approvers count once.</summary>
    [Fact]
    public void Approvals_RequireIndependentApprovers()
    {
        var grant = Request(30);

        Assertions.ViolatesRule("sod.self_approval", () => grant.Approve("requester", _fixture.Compliance, _fixture.Now));
        grant.Approve("approver-1", _fixture.Compliance, _fixture.Now);
        Assertions.ViolatesRule("sod.duplicate_approver", () => grant.Approve("approver-1", _fixture.Compliance, _fixture.Now));
    }

    /// <summary>A used grant must be reviewed after it ends, by someone other than the requester.</summary>
    [Fact]
    public void Review_IsRequiredAfterUse()
    {
        var grant = Request(30);
        grant.Approve("approver-1", _fixture.Compliance, _fixture.Now);
        grant.Approve("approver-2", _fixture.Compliance, _fixture.Now);
        var afterExpiry = _fixture.Now.AddMinutes(31);

        Assertions.ViolatesRule("breakglass.review_premature", () => grant.RecordReview("reviewer", "early", _fixture.Now));
        Assert.True(grant.RequiresReview(afterExpiry));
        Assertions.ViolatesRule("sod.self_review", () => grant.RecordReview("requester", "self", afterExpiry));
        grant.RecordReview("reviewer", "Access appropriate for incident INC-1", afterExpiry);

        Assert.False(grant.RequiresReview(afterExpiry));
    }

    /// <summary>Revocation ends access immediately.</summary>
    [Fact]
    public void Revoke_EndsAccess()
    {
        var grant = Request(30);
        grant.Approve("approver-1", _fixture.Compliance, _fixture.Now);
        grant.Approve("approver-2", _fixture.Compliance, _fixture.Now);

        grant.Revoke("approver-1", "Incident resolved", _fixture.Now.AddMinutes(5));

        Assert.False(grant.IsActiveAt(_fixture.Now.AddMinutes(6)));
        Assert.True(grant.RequiresReview(_fixture.Now.AddMinutes(6)));
    }

    /// <summary>Profiles without a break-glass definition (here SOX alone) do not permit emergency access.</summary>
    [Fact]
    public void ProfileWithoutBreakGlass_Refuses() =>
        Assertions.ViolatesRule("breakglass.not_permitted", () => BreakGlassGrant.Request(
            Guid.NewGuid(), [], "incident", 10, Profiles.Compose("sox"), new GrantReferences(new Dictionary<string, Domain.Catalog.McpServer>(), new Dictionary<string, Domain.Personas.Persona>()), "requester", _fixture.Now));

    /// <summary>
    /// Creates a request for the fixture PHI tool.
    /// </summary>
    private BreakGlassGrant Request(int minutes) => BreakGlassGrant.Request(
        Guid.NewGuid(),
        [new ContractGrant("pharmacy_user", CatalogFixture.ServerKey, CatalogFixture.PhiTool, ["claims"], null)],
        "Incident INC-1",
        minutes,
        _fixture.Compliance,
        _fixture.References(_fixture.Server()),
        "requester",
        _fixture.Now);
}
