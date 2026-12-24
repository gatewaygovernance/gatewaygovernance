using Registry.Domain.Agents;
using Registry.Domain.Attestations;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Agents;

/// <summary>
/// Registration, update and transition rules that do not depend on the regulatory scenario.
/// </summary>
public sealed class AgentRegistrationTests
{
    private const string Hipaa = "hipaa:phi:baa";

    /// <summary>A category from an inactive profile is rejected: under PCI+GLBA there is no "phi".</summary>
    [Fact]
    public void Register_WithCategoryFromInactiveProfile_IsRejected()
    {
        var fixture = new AgentFixture("pci-dss+glba:cardholder:pci-aoc");
        var definition = fixture.Definition() with { SensitiveDataCategories = ["phi"] };

        Assertions.ViolatesRule("compliance.unknown_category", () => Agent.Register("other", definition, fixture.Compliance, fixture.Now));
    }

    /// <summary>The creation path assigns the class; an omitted class is filled in (agent-class).</summary>
    /// <param name="createdVia">Creation path.</param>
    /// <param name="expected">Assigned class.</param>
    [Theory]
    [InlineData(CreatedVia.EngineeringPipeline, AgentClass.Application)]
    [InlineData(CreatedVia.LowCode, AgentClass.Enterprise)]
    public void Register_AssignsClassFromCreationPath(CreatedVia createdVia, AgentClass expected)
    {
        var fixture = new AgentFixture(Hipaa);
        var definition = fixture.Definition() with { Class = null, CreatedVia = createdVia };

        Assert.Equal(expected, Agent.Register("derived", definition, fixture.Compliance, fixture.Now).Class);
    }

    /// <summary>A declared class that contradicts the creation path is refused, on registration and on update (agent-class).</summary>
    [Fact]
    public void DeclaredClass_ContradictingCreationPath_IsRejected()
    {
        var fixture = new AgentFixture(Hipaa);
        var selfDeclared = fixture.Definition() with { Class = AgentClass.Application, CreatedVia = CreatedVia.LowCode };

        Assertions.ViolatesRule("agent.class_mismatch", () => Agent.Register("self-declared", selfDeclared, fixture.Compliance, fixture.Now));
        Assertions.ViolatesRule("agent.class_mismatch", () => fixture.Agent.Update(fixture.Definition() with { Class = AgentClass.Enterprise }, fixture.Compliance, fixture.Now));
    }

    /// <summary>Material changes are only allowed while the agent is in Draft.</summary>
    [Fact]
    public void MaterialChange_OutsideDraft_IsRejected()
    {
        var fixture = new AgentFixture(Hipaa).WithRequiredAgreement().WithApprovedAssessment();
        fixture.Agent.TransitionTo(LifecycleState.Approved, fixture.Context(), null);

        Assertions.ViolatesRule(
            "lifecycle.requires_draft",
            () => fixture.Agent.Update(fixture.Definition(riskTier: 4), fixture.Compliance, fixture.Now));
    }

    /// <summary>Re-applying the same definition reports no change (import idempotency relies on this).</summary>
    [Fact]
    public void Update_WithSameDefinition_ReportsUnchanged()
    {
        var fixture = new AgentFixture(Hipaa);

        Assert.False(fixture.Agent.Update(fixture.Agent.ToDefinition(), fixture.Compliance, fixture.Now));
    }

    /// <summary>Lifecycle states cannot be skipped.</summary>
    [Fact]
    public void Draft_ToActive_IsInvalid()
    {
        var fixture = new AgentFixture(Hipaa);

        Assertions.ViolatesRule("lifecycle.invalid_transition", () => fixture.Agent.TransitionTo(LifecycleState.Active, fixture.Context(), null));
    }

    /// <summary>Retirement is terminal, and only reachable through the retirement process.</summary>
    [Fact]
    public void Retired_CannotBeReactivated()
    {
        var fixture = new AgentFixture(Hipaa);
        Assertions.ViolatesRule("lifecycle.use_retirement", () => fixture.Agent.TransitionTo(LifecycleState.Retired, fixture.Context(), "decommissioned"));
        fixture.Agent.BeginRetirement("decommissioned", fixture.Now);
        fixture.Agent.CompleteRetirement(fixture.Now);

        Assertions.ViolatesRule("lifecycle.invalid_transition", () => fixture.Agent.TransitionTo(LifecycleState.Draft, fixture.Context(), null));
    }

    /// <summary>Only the agent's own environment principals can be attested.</summary>
    [Fact]
    public void Attestation_OfUnknownPrincipal_IsRejected()
    {
        var fixture = new AgentFixture(Hipaa);

        Assertions.ViolatesRule(
            "attestation.subject_unknown",
            () => Attestation.ForAgent(fixture.Agent, "wif", "someone-else", "attester", "evidence", fixture.Now.AddDays(1), fixture.Now));
    }
}
