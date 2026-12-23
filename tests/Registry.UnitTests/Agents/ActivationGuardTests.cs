using Registry.Domain.Agents;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Agents;

/// <summary>
/// Approved to Active guards (attestation, environments, agreements still in force) under every scenario.
/// </summary>
public sealed class ActivationGuardTests
{
    /// <summary>Activation needs a current attestation of one of the agent's principals.</summary>
    [Theory]
    [MemberData(nameof(ProfileScenario.Keys), MemberType = typeof(ProfileScenario))]
    public void Activate_WithoutAttestation_IsBlocked(string scenario)
    {
        var fixture = Approved(scenario);

        Assertions.ViolatesRule("attestation.missing_or_expired", () => fixture.Agent.TransitionTo(LifecycleState.Active, fixture.Context(), null));
    }

    /// <summary>An expired attestation does not count.</summary>
    [Theory]
    [MemberData(nameof(ProfileScenario.Keys), MemberType = typeof(ProfileScenario))]
    public void Activate_WithExpiredAttestation_IsBlocked(string scenario)
    {
        var fixture = Approved(scenario).WithAttestation(TimeSpan.FromDays(1));
        var later = fixture.Now.AddDays(2);

        Assertions.ViolatesRule("attestation.missing_or_expired", () => fixture.Agent.TransitionTo(LifecycleState.Active, fixture.Context(later), null));
    }

    /// <summary>A vendor agreement that lapsed after approval blocks activation.</summary>
    [Theory]
    [MemberData(nameof(ProfileScenario.Keys), MemberType = typeof(ProfileScenario))]
    public void Activate_AfterAgreementExpiry_IsBlocked(string scenario)
    {
        var fixture = Approved(scenario).WithAttestation(TimeSpan.FromDays(800));
        var afterExpiry = fixture.Now.AddYears(1).AddDays(1);

        Assertions.ViolatesRule("vendor.agreement_missing", () => fixture.Agent.TransitionTo(LifecycleState.Active, fixture.Context(afterExpiry), null));
    }

    /// <summary>With an attestation the agent activates, can be suspended, and can be reinstated.</summary>
    [Theory]
    [MemberData(nameof(ProfileScenario.Keys), MemberType = typeof(ProfileScenario))]
    public void Activate_Suspend_Reinstate_Succeeds(string scenario)
    {
        var fixture = Approved(scenario).WithAttestation(TimeSpan.FromDays(90));

        fixture.Agent.TransitionTo(LifecycleState.Active, fixture.Context(), null);
        fixture.Agent.TransitionTo(LifecycleState.Suspended, fixture.Context(), "rate ceiling breached");
        fixture.Agent.TransitionTo(LifecycleState.Active, fixture.Context(), "reviewed");

        Assert.Equal(LifecycleState.Active, fixture.Agent.LifecycleState);
        Assert.Equal(4, fixture.Agent.DomainEvents.OfType<AgentStateChanged>().Count());
    }

    /// <summary>
    /// Returns a fixture whose agent has already been approved.
    /// </summary>
    private static AgentFixture Approved(string scenario)
    {
        var fixture = new AgentFixture(scenario).WithRequiredAgreement().WithApprovedAssessment();
        fixture.Agent.TransitionTo(LifecycleState.Approved, fixture.Context(), null);
        return fixture;
    }
}
