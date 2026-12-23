using Registry.Domain.Agents;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Agents;

/// <summary>
/// Draft to Approved guards, run under every regulatory scenario with identical expectations.
/// </summary>
public sealed class ApprovalGuardTests
{
    /// <summary>Approval needs a risk assessment.</summary>
    [Theory]
    [MemberData(nameof(ProfileScenario.Keys), MemberType = typeof(ProfileScenario))]
    public void Approve_WithoutAssessment_IsBlocked(string scenario)
    {
        var fixture = new AgentFixture(scenario).WithRequiredAgreement();

        Assertions.ViolatesRule("risk.assessment_missing", () => fixture.Agent.TransitionTo(LifecycleState.Approved, fixture.Context(), null));
    }

    /// <summary>Approval needs the approvals and roles the active profiles require for the tier.</summary>
    [Theory]
    [MemberData(nameof(ProfileScenario.Keys), MemberType = typeof(ProfileScenario))]
    public void Approve_WithoutRequiredApprovals_IsBlocked(string scenario)
    {
        var fixture = new AgentFixture(scenario).WithRequiredAgreement().WithUnapprovedAssessment();

        var exception = Assertions.ViolatesRule(
            "risk.approvals_insufficient",
            () => fixture.Agent.TransitionTo(LifecycleState.Approved, fixture.Context(), null));
        Assert.Contains(exception.Violations, v => v.Code == "risk.approver_role_missing");
    }

    /// <summary>Approval needs every vendor to hold the agreement the agent's category requires (BAA, AOC, ...).</summary>
    [Theory]
    [MemberData(nameof(ProfileScenario.Keys), MemberType = typeof(ProfileScenario))]
    public void Approve_WithoutVendorAgreement_IsBlocked(string scenario)
    {
        var fixture = new AgentFixture(scenario).WithApprovedAssessment();

        var exception = Assertions.ViolatesRule(
            "vendor.agreement_missing",
            () => fixture.Agent.TransitionTo(LifecycleState.Approved, fixture.Context(), null));
        Assert.Contains(fixture.Scenario.RequiredAgreement, exception.Message);
    }

    /// <summary>With all evidence present the agent is approved and a state-change event is raised for the outbox.</summary>
    [Theory]
    [MemberData(nameof(ProfileScenario.Keys), MemberType = typeof(ProfileScenario))]
    public void Approve_WithAllEvidence_Succeeds(string scenario)
    {
        var fixture = new AgentFixture(scenario).WithRequiredAgreement().WithApprovedAssessment();

        fixture.Agent.TransitionTo(LifecycleState.Approved, fixture.Context(), "approved by CAB");

        Assert.Equal(LifecycleState.Approved, fixture.Agent.LifecycleState);
        var stateChanged = Assert.Single(fixture.Agent.DomainEvents.OfType<AgentStateChanged>());
        Assert.Equal(LifecycleState.Draft, stateChanged.From);
        Assert.Equal("approved by CAB", stateChanged.Reason);
    }

    /// <summary>An assessment for a different tier than the agent's does not count.</summary>
    [Theory]
    [MemberData(nameof(ProfileScenario.Keys), MemberType = typeof(ProfileScenario))]
    public void Approve_WithAssessmentForOtherTier_IsBlocked(string scenario)
    {
        var fixture = new AgentFixture(scenario).WithRequiredAgreement().WithApprovedAssessment();
        fixture.Agent.Update(fixture.Definition(riskTier: 4), fixture.Compliance, fixture.Now);

        Assertions.ViolatesRule("risk.tier_mismatch", () => fixture.Agent.TransitionTo(LifecycleState.Approved, fixture.Context(), null));
    }
}
