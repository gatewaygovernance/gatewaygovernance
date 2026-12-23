using Registry.Domain.Risk;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Risk;

/// <summary>
/// Separation-of-duties rules on risk assessment approvals (SP-06).
/// </summary>
public sealed class RiskAssessmentTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);

    /// <summary>The assessor cannot approve their own assessment.</summary>
    [Fact]
    public void Assessor_CannotApprove()
    {
        var assessment = new RiskAssessment(Guid.NewGuid(), 3, "alice", "summary", null, Now);

        Assertions.ViolatesRule("sod.self_approval", () => assessment.Approve("alice", "Registry.Approver", null, Now));
    }

    /// <summary>Each approver may approve once, so one person cannot satisfy a two-approval rule alone.</summary>
    [Fact]
    public void Approver_CannotApproveTwice()
    {
        var assessment = new RiskAssessment(Guid.NewGuid(), 3, "alice", "summary", null, Now);
        assessment.Approve("bob", "Registry.Approver", null, Now);

        Assertions.ViolatesRule("sod.duplicate_approver", () => assessment.Approve("bob", "PrivacyOfficer", null, Now));
    }

    /// <summary>Tiers outside 1-4 are rejected.</summary>
    [Fact]
    public void Tier_OutOfRange_IsRejected() =>
        Assertions.ViolatesRule("validation.tier_out_of_range", () => _ = new RiskAssessment(Guid.NewGuid(), 5, "alice", "summary", null, Now));
}
