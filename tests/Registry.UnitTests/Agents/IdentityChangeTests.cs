using Registry.Domain.Agents;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Agents;

/// <summary>
/// Identity and registration-field rules (security audit 2026-11): outside Draft an editor cannot add, change,
/// relabel or remove identities, a disabled principal never comes back active, each environment holds one live
/// identity, and the sponsor and creation path are fixed at registration.
/// </summary>
public sealed class IdentityChangeTests
{
    private const string Hipaa = "hipaa:phi:baa";

    /// <summary>Through an update, every kind of identity change on an approved agent is refused.</summary>
    [Fact]
    public void IdentityChange_ThroughUpdateOutsideDraft_IsRefused()
    {
        var fixture = Approved();
        var current = fixture.Agent.ToDefinition();
        var prod = current.Environments[0];
        var changes = new[]
        {
            current with { Environments = [prod, new AgentEnvironment(EnvironmentType.Staging, "spn-attacker")] },
            current with { Environments = [prod with { IdentityPrincipalId = "spn-attacker" }] },
            current with { Environments = [prod with { EnvironmentType = EnvironmentType.Staging }] },
            current with { Environments = [prod with { IdentityProvider = "other-idp" }] },
            current with { Environments = [] },
        };

        foreach (var change in changes)
        {
            Assertions.ViolatesRule("agent.identity_change_requires_identity_admin", () => fixture.Agent.Update(change, fixture.Compliance, fixture.Now));
        }

        Assert.False(fixture.Agent.Update(current with { Name = current.Name }, fixture.Compliance, fixture.Now));
    }

    /// <summary>The identity administration path adds an identity to a live agent suspended, not active.</summary>
    [Fact]
    public void ReplaceIdentities_OnLiveAgent_AddsSuspendedIdentity()
    {
        var fixture = Approved();
        var prod = fixture.Agent.Environments[0].ToEnvironment();

        Assert.True(fixture.Agent.ReplaceIdentities([prod, new AgentEnvironment(EnvironmentType.Staging, "spn-staging")], "staging rollout", fixture.Now));

        Assert.Equal(IdentityState.Suspended, Assert.Single(fixture.Agent.Environments, e => e.EnvironmentType == EnvironmentType.Staging).State);
        Assert.Equal(IdentityState.Active, fixture.Agent.IdentityIn(EnvironmentType.Prod)!.State);
        Assertions.ViolatesRule(
            "agent.sponsor_override_immutable",
            () => fixture.Agent.ReplaceIdentities([prod with { SponsorOverrideId = Guid.NewGuid() }], "self-sponsor", fixture.Now));
    }

    /// <summary>A disabled identity is kept when omitted, cannot be relabelled, and a new principal takes its place.</summary>
    [Fact]
    public void DisabledIdentity_IsNeverRecreatedActive()
    {
        var fixture = new AgentFixture(Hipaa);
        var agent = fixture.Agent;
        var disabled = agent.Environments[0].ToEnvironment();
        agent.SetIdentityState(EnvironmentType.Prod, IdentityState.Disabled, "compromised", fixture.Now);

        agent.Update(fixture.Definition() with { Environments = [] }, fixture.Compliance, fixture.Now);
        Assert.Equal(IdentityState.Disabled, Assert.Single(agent.Environments).State);

        Assertions.ViolatesRule("agent.identity_disabled", () => agent.Update(fixture.Definition() with { Environments = [disabled with { EnvironmentType = EnvironmentType.Staging }] }, fixture.Compliance, fixture.Now));
        Assertions.ViolatesRule("agent.identity_disabled", () => agent.ReplaceIdentities([disabled with { EnvironmentType = EnvironmentType.Dev }], "reuse", fixture.Now));

        agent.ReplaceIdentities([new AgentEnvironment(EnvironmentType.Prod, "spn-replacement")], "rotate", fixture.Now);
        Assert.Equal(2, agent.Environments.Count);
        Assert.Equal("spn-replacement", agent.IdentityIn(EnvironmentType.Prod)!.IdentityPrincipalId);
        Assert.Equal(IdentityState.Disabled, agent.Environments.Single(e => e.IdentityPrincipalId == disabled.IdentityPrincipalId).State);
    }

    /// <summary>An environment holds one live identity, and a principal is listed once.</summary>
    [Fact]
    public void DuplicateIdentities_AreRefused()
    {
        var fixture = new AgentFixture(Hipaa);
        var prod = fixture.Agent.Environments[0].ToEnvironment();

        Assertions.ViolatesRule(
            "agent.environment_identity_duplicate",
            () => fixture.Agent.Update(fixture.Definition() with { Environments = [prod, new AgentEnvironment(EnvironmentType.Prod, "spn-second")] }, fixture.Compliance, fixture.Now));
        Assertions.ViolatesRule(
            "agent.principal_duplicate",
            () => fixture.Agent.Update(fixture.Definition() with { Environments = [prod, prod with { EnvironmentType = EnvironmentType.Staging }] }, fixture.Compliance, fixture.Now));
    }

    /// <summary>Identity state operations act on the environment's live identity, not on a disabled one before it.</summary>
    [Fact]
    public void IdentityStateOperations_TargetTheLiveIdentity()
    {
        var fixture = new AgentFixture(Hipaa);
        var agent = fixture.Agent;
        agent.SetIdentityState(EnvironmentType.Prod, IdentityState.Disabled, "compromised", fixture.Now);
        agent.ReplaceIdentities([new AgentEnvironment(EnvironmentType.Prod, "spn-replacement")], "rotate", fixture.Now);

        agent.SetIdentityState(EnvironmentType.Prod, IdentityState.Suspended, "investigation", fixture.Now);

        Assert.Equal(IdentityState.Suspended, agent.Environments.Single(e => e.IdentityPrincipalId == "spn-replacement").State);
        agent.BeginRetirement("decommissioned", fixture.Now);
        Assert.Equal("spn-replacement", Assert.Single(agent.DisableIdentitiesForRetirement(fixture.Now)).IdentityPrincipalId);
    }

    /// <summary>The sponsor and the creation path (and so the class) do not change through an update, even in Draft.</summary>
    [Fact]
    public void SponsorAndCreationPath_AreFixedAtRegistration()
    {
        var fixture = new AgentFixture(Hipaa);

        Assertions.ViolatesRule("agent.sponsor_immutable", () => fixture.Agent.Update(fixture.Definition() with { SponsorId = Guid.NewGuid() }, fixture.Compliance, fixture.Now));
        Assertions.ViolatesRule("agent.class_immutable", () => fixture.Agent.Update(fixture.Definition() with { Class = null, CreatedVia = CreatedVia.LowCode }, fixture.Compliance, fixture.Now));
        Assertions.ViolatesRule("agent.class_immutable", () => fixture.Agent.Update(fixture.Definition() with { Class = AgentClass.Enterprise }, fixture.Compliance, fixture.Now, enforceClassRule: false));
    }

    /// <summary>
    /// Returns a fixture whose agent is approved.
    /// </summary>
    private static AgentFixture Approved()
    {
        var fixture = new AgentFixture(Hipaa).WithRequiredAgreement().WithApprovedAssessment();
        fixture.Agent.TransitionTo(LifecycleState.Approved, fixture.Context(), null);
        return fixture;
    }
}
