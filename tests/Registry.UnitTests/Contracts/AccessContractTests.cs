using Registry.Domain.Catalog;
using Registry.Domain.Contracts;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Contracts;

/// <summary>
/// Grant validation, the submit/review/approve workflow with separation of duties, and enforceability.
/// </summary>
public sealed class AccessContractTests
{
    private readonly CatalogFixture _fixture = new();

    /// <summary>A valid draft records its author in the approval chain.</summary>
    [Fact]
    public void Draft_IsCreatedWithHistory()
    {
        var contract = Draft();

        Assert.Equal(ContractStatus.Draft, contract.Status);
        Assert.Equal("author", Assert.Single(contract.History).ActorId);
    }

    /// <summary>A grant may not reach a regulated category the agent does not declare (audit 2026-11, finding 3).</summary>
    [Fact]
    public void GrantOverUndeclaredCategory_IsRejected()
    {
        Assertions.ViolatesRule(
            "contract.category_not_declared",
            () => AccessContract.Draft(Guid.NewGuid(), 1, _fixture.Terms(), _fixture.Compliance, _fixture.References(_fixture.Server()), [], "author", _fixture.Now));
        Assert.Single(GrantValidator.UndeclaredCategories(_fixture.Terms().Grants, [], _fixture.Compliance));
        Assert.Empty(GrantValidator.UndeclaredCategories(_fixture.Terms().Grants, ["phi"], _fixture.Compliance));
    }

    /// <summary>A revoked version stays the re-tier baseline when no approved one remains (audit 2026-11, finding 3).</summary>
    [Fact]
    public void RevokedVersion_IsTheRetierBaseline()
    {
        var revoked = Approved(_fixture.Terms());
        revoked.Revoke("approver", "withdrawn", _fixture.Now);
        var draft = Draft();

        Assert.Same(revoked, Domain.Risk.Retiering.Baseline([revoked, draft]));
        var approved = Approved(_fixture.Terms());
        Assert.Same(approved, Domain.Risk.Retiering.Baseline([revoked, approved, draft]));
        Assert.Null(Domain.Risk.Retiering.Baseline([draft]));
    }

    /// <summary>Personas must come from the active profiles.</summary>
    [Fact]
    public void UnknownPersona_IsRejected() =>
        Assertions.ViolatesRule("compliance.unknown_persona", () => Draft(_fixture.Terms(persona: "teller")));

    /// <summary>A grant must acknowledge exactly the tool's data classes.</summary>
    [Fact]
    public void DataClassMismatch_IsRejected() =>
        Assertions.ViolatesRule("contract.data_classes_mismatch", () => Draft(_fixture.Terms(dataClasses: ["claims", "clinical"])));

    /// <summary>Grants for unknown tools are rejected.</summary>
    [Fact]
    public void UnknownTool_IsRejected()
    {
        var terms = _fixture.Terms() with { Grants = [new ContractGrant("pharmacy_user", CatalogFixture.ServerKey, "nope", ["claims"], null)] };

        Assertions.ViolatesRule("contract.tool_not_found", () => Draft(terms));
    }

    /// <summary>Submit, review and approve by three different people yields an enforceable contract.</summary>
    [Fact]
    public void Workflow_WithDistinctActors_Approves()
    {
        var contract = Draft();

        contract.Submit("pipeline", _fixture.Now);
        contract.Review("reviewer", accept: true, null, _fixture.Now);
        contract.Approve("approver", "ok", _fixture.Now);

        Assert.Equal(ContractStatus.Approved, contract.Status);
        Assert.True(contract.IsEnforceableAt(_fixture.Now));
        Assert.Equal(3, contract.DomainEvents.OfType<ContractChanged>().Count());
    }

    /// <summary>The submitter cannot review.</summary>
    [Fact]
    public void Submitter_CannotReview()
    {
        var contract = Draft();
        contract.Submit("alice", _fixture.Now);

        Assertions.ViolatesRule("sod.reviewer_is_submitter", () => contract.Review("alice", true, null, _fixture.Now));
    }

    /// <summary>The approver must differ from both submitter and reviewer.</summary>
    [Theory]
    [InlineData("alice")]
    [InlineData("bob")]
    public void Approver_MustBeIndependent(string approver)
    {
        var contract = Draft();
        contract.Submit("alice", _fixture.Now);
        contract.Review("bob", true, null, _fixture.Now);

        Assertions.ViolatesRule("sod.approver_not_independent", () => contract.Approve(approver, null, _fixture.Now));
    }

    /// <summary>Grants are frozen once submitted.</summary>
    [Fact]
    public void SubmittedContract_CannotBeEdited()
    {
        var contract = Draft();
        contract.Submit("alice", _fixture.Now);

        Assertions.ViolatesRule(
            "lifecycle.invalid_transition",
            () => contract.UpdateDraft(_fixture.Terms(), _fixture.Compliance, _fixture.References(_fixture.Server()), ["phi"], "alice", _fixture.Now));
    }

    /// <summary>Rejecting at review requires a comment.</summary>
    [Fact]
    public void Rejection_RequiresComment()
    {
        var contract = Draft();
        contract.Submit("alice", _fixture.Now);

        Assertions.ViolatesRule("validation.comment_required", () => contract.Review("bob", accept: false, null, _fixture.Now));
    }

    /// <summary>Revoked contracts are never enforceable; future-dated contracts are not yet enforceable.</summary>
    [Fact]
    public void Enforceability_FollowsStatusAndWindow()
    {
        var contract = Approved(_fixture.Terms() with { EffectiveFrom = _fixture.Now.AddDays(1) });
        Assert.False(contract.IsEnforceableAt(_fixture.Now));
        Assert.True(contract.IsEnforceableAt(_fixture.Now.AddDays(2)));

        contract.Revoke("approver", "incident", _fixture.Now.AddDays(3));
        Assert.False(contract.IsEnforceableAt(_fixture.Now.AddDays(4)));
        Assertions.ViolatesRule("lifecycle.invalid_transition", () => contract.Revoke("approver", "again", _fixture.Now));
    }

    /// <summary>A shadow period within 14 days of the effective date is accepted and kept.</summary>
    [Fact]
    public void ShadowPeriod_WithinLimit_IsAccepted()
    {
        var until = _fixture.Now.AddDays(AccessContract.MaxShadowDays);

        var contract = Draft(_fixture.Terms() with { ShadowUntil = until });

        Assert.Equal(until, contract.ShadowUntil);
    }

    /// <summary>Shadow periods longer than 14 days, or ending before the effective date, are rejected.</summary>
    /// <param name="days">Shadow end relative to the effective date.</param>
    [Theory]
    [InlineData(15)]
    [InlineData(0)]
    [InlineData(-1)]
    public void ShadowPeriod_OutOfRange_IsRejected(int days) =>
        Assertions.ViolatesRule("contract.shadow_invalid", () => Draft(_fixture.Terms() with { ShadowUntil = _fixture.Now.AddDays(days) }));

    /// <summary>
    /// Creates a draft against the fixture server.
    /// </summary>
    private AccessContract Draft(ContractTerms? terms = null) =>
        AccessContract.Draft(Guid.NewGuid(), 1, terms ?? _fixture.Terms(), _fixture.Compliance, _fixture.References(_fixture.Server()), ["phi"], "author", _fixture.Now);

    /// <summary>
    /// Creates a contract taken through the full approval workflow.
    /// </summary>
    private AccessContract Approved(ContractTerms terms)
    {
        var contract = Draft(terms);
        contract.Submit("pipeline", _fixture.Now);
        contract.Review("reviewer", true, null, _fixture.Now);
        contract.Approve("approver", null, _fixture.Now);
        return contract;
    }
}
