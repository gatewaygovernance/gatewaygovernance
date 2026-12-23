using Registry.Domain.Risk;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Risk;

/// <summary>
/// Security audit 2026-11, finding 8: the effective tier is the highest approved tier, so an editor posting a newer,
/// unapproved, lower assessment cannot lower a re-tiered agent's controls.
/// </summary>
public sealed class EffectiveRiskTierTests
{
    /// <summary>An unapproved later assessment does not undo an approved re-tier.</summary>
    [Fact]
    public void UnapprovedLowerAssessment_DoesNotLowerTheTier()
    {
        var fixture = new AgentFixture("hipaa:phi:baa", riskTier: 2);
        var retier = new RiskAssessment(fixture.Agent.Id, 4, "assessor", "re-tier", null, fixture.Now);
        var requirement = fixture.Compliance.ApprovalRequirementFor(4);
        var roles = requirement.RequiredRoles.ToList();
        for (var i = 0; i < requirement.RequiredApprovals; i++) retier.Approve($"approver-{i}", i < roles.Count ? roles[i] : "Registry.Approver", null, fixture.Now);
        var lower = new RiskAssessment(fixture.Agent.Id, 1, "editor", "lower", null, fixture.Now.AddDays(1));

        Assert.Equal(4, EffectiveRiskTier.For(2, [retier, lower], fixture.Compliance));
        Assert.Equal(2, EffectiveRiskTier.For(2, [lower], fixture.Compliance));
    }
}
