using Registry.Domain.Agents;
using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Domain.Lifecycle;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Agents;

/// <summary>
/// ADR-0012 slice 4: lifecycle timings, expiry and recertification, sponsor departure, retirement, separation of
/// duties on approval, and the lifecycle events each change records.
/// </summary>
public sealed class AgentLifecycleTests
{
    private const string Hipaa = "hipaa:phi:baa";

    /// <summary>Unset values keep the platform defaults; set values compose shortest-wins.</summary>
    [Fact]
    public void LifecycleRules_ComposeShortestOverDefaults()
    {
        var composed = LifecycleRules.Compose(
        [
            new LifecycleRules(Enterprise: new ClassLifecycle(60, null), SponsorDepartureGraceBusinessDays: 10),
            new LifecycleRules(Enterprise: new ClassLifecycle(120, 30)),
        ]);

        Assert.Equal(new ClassLifecycle(60, 30), composed.Enterprise);
        Assert.Equal(new ClassLifecycle(null, 365), composed.Application);
        Assert.Equal(10, composed.DepartureGrace);
        Assert.Equal(30, composed.PersonaGrace);
        Assert.Equal(LifecycleRules.Default, LifecycleRules.Compose([]));
    }

    /// <summary>Out-of-range values are rejected.</summary>
    [Fact]
    public void LifecycleRules_RejectOutOfRange()
    {
        var errors = new List<string>();

        LifecycleRules.Validate(new LifecycleRules(Application: new ClassLifecycle(0, 5000)), errors);

        Assert.Equal(2, errors.Count);
    }

    /// <summary>Business days skip weekends.</summary>
    [Fact]
    public void BusinessDays_SkipWeekends()
    {
        var friday = new DateTimeOffset(2026, 11, 6, 9, 0, 0, TimeSpan.Zero);

        Assert.Equal(DayOfWeek.Monday, BusinessDays.Add(friday, 1).DayOfWeek);
        Assert.Equal(friday.AddDays(7), BusinessDays.Add(friday, 5));
    }

    /// <summary>Activation schedules recertification for the class; a lapsed agent is suspended and cannot be reactivated until recertified.</summary>
    [Fact]
    public void LapsedAgent_IsSuspendedUntilRecertified()
    {
        var fixture = Active();
        Assert.Equal(fixture.Now.AddDays(365), fixture.Agent.RecertificationDueAt);
        Assert.Null(fixture.Agent.ExpiresAt);

        var later = fixture.Now.AddDays(366);
        Assert.True(fixture.Agent.IsLapsed(later));
        Assert.True(fixture.Agent.SuspendForLifecycle("recertification overdue", later));
        Assertions.ViolatesRule("lifecycle.recertification_overdue", () => fixture.Agent.TransitionTo(LifecycleState.Active, fixture.Context(later) with { Attestations = [] }, null));

        fixture.Agent.Recertify(fixture.Compliance.Lifecycle, "renew", later);
        Assert.Equal(later.AddDays(365), fixture.Agent.RecertificationDueAt);
        Assert.Contains(fixture.Agent.DomainEvents.OfType<AgentLifecycleEvent>(), e => e.Kind == AgentLifecycleKinds.Recertified);
    }

    /// <summary>A departed sponsor starts the timer; activation is refused while vacant; reassignment clears it.</summary>
    [Fact]
    public void SponsorDeparture_BlocksUntilReassigned()
    {
        var fixture = Active();
        var sponsor = fixture.Agent.SponsorId;
        var deadline = BusinessDays.Add(fixture.Now, 5);

        Assert.True(fixture.Agent.MarkPersonDeparted(sponsor, deadline, fixture.Now));
        Assert.False(fixture.Agent.MarkPersonDeparted(sponsor, deadline, fixture.Now));
        Assert.False(fixture.Agent.IsSponsorReassignmentOverdue(fixture.Now));
        Assert.True(fixture.Agent.IsSponsorReassignmentOverdue(deadline));

        var suspended = fixture.Agent.SuspendForVacancy(deadline);
        Assert.Equal(LifecycleState.Suspended, fixture.Agent.LifecycleState);
        Assert.Equal(IdentityState.Suspended, Assert.Single(suspended).State);
        Assertions.ViolatesRule("sponsor.vacant", () => fixture.Agent.TransitionTo(LifecycleState.Active, fixture.Context(deadline), null));

        fixture.Agent.ReassignSponsor(Guid.NewGuid(), "new team lead", deadline);
        Assert.Null(fixture.Agent.SponsorVacantSince);
    }

    /// <summary>Retirement denies first, disables identities, and finishes only through the process.</summary>
    [Fact]
    public void Retirement_DeniesThenRetires()
    {
        var fixture = Active();

        Assert.True(fixture.Agent.BeginRetirement("decommissioned", fixture.Now));
        Assert.False(fixture.Agent.BeginRetirement("again", fixture.Now));
        Assert.Equal(LifecycleState.Retiring, fixture.Agent.LifecycleState);
        Assertions.ViolatesRule("lifecycle.retiring", () => fixture.Agent.SetIdentityState(EnvironmentType.Prod, IdentityState.Active, "undo", fixture.Now));

        Assert.Single(fixture.Agent.DisableIdentitiesForRetirement(fixture.Now));
        Assert.Empty(fixture.Agent.DisableIdentitiesForRetirement(fixture.Now));
        fixture.Agent.CompleteRetirement(fixture.Now);

        Assert.Equal(LifecycleState.Retired, fixture.Agent.LifecycleState);
    }

    /// <summary>The registrant and the sponsor cannot approve.</summary>
    [Fact]
    public void Approval_BySponsorOrRegistrant_IsRefused()
    {
        var fixture = new AgentFixture(Hipaa).WithRequiredAgreement().WithApprovedAssessment();
        var agent = Agent.Register("sod-agent", fixture.Definition(), fixture.Compliance, fixture.Now, createdBy: "editor-1");
        var context = fixture.Context() with { LatestAssessment = new Domain.Risk.RiskAssessment(agent.Id, agent.RiskTier, "a", "s", null, fixture.Now) };

        Assertions.ViolatesRule("sod.creator_approval", () => agent.TransitionTo(LifecycleState.Approved, context with { ActorId = "editor-1" }, null));
        Assertions.ViolatesRule("sod.sponsor_approval", () => agent.TransitionTo(LifecycleState.Approved, context with { ActorPersonId = agent.SponsorId }, null));
    }

    /// <summary>
    /// Approver separation (audit 2026-11, findings 6 and 7): a per-environment sponsor is refused like the sponsor,
    /// and a caller without a person record is refused because separation cannot be shown.
    /// </summary>
    [Fact]
    public void ApproverSeparation_CoversSponsorOverrides_AndFailsClosed()
    {
        var fixture = new AgentFixture(Hipaa);
        var labSponsor = Guid.NewGuid();
        var agent = Agent.Register(
            "sod-override",
            fixture.Definition() with { Environments = [new AgentEnvironment(EnvironmentType.Prod, "spn-sod-override", SponsorOverrideId: labSponsor)] },
            fixture.Compliance,
            fixture.Now,
            createdBy: "editor-1");

        Assert.Contains(AgentGuards.ForApprover(agent, "approver-1", labSponsor), v => v.Code == "sod.sponsor_approval");
        Assert.Contains(AgentGuards.ForApprover(agent, "approver-1", null), v => v.Code == "sod.approver_unidentified");
        Assert.Empty(AgentGuards.ForApprover(agent, "approver-1", Guid.NewGuid()));
    }

    /// <summary>Registration records an identity-created event per identity.</summary>
    [Fact]
    public void Registration_RecordsIdentityCreated()
    {
        var fixture = new AgentFixture(Hipaa);

        Assert.Single(fixture.Agent.DomainEvents.OfType<AgentLifecycleEvent>(), e => e.Kind == AgentLifecycleKinds.IdentityCreated);
    }

    /// <summary>Reduce and retire need notes; grants added since the previous cycle are listed.</summary>
    [Fact]
    public void Recertification_ListsAddedGrants()
    {
        var now = DateTimeOffset.UtcNow;
        var agentId = Guid.NewGuid();
        var first = Recertification.Record(agentId, RecertificationDecision.Renew, "reviewer", null, ["p/s/a"], null, now);

        var second = Recertification.Record(agentId, RecertificationDecision.Reduce, "reviewer", "drop b", ["p/s/a", "p/s/b"], first, now);

        Assert.Equal(["p/s/b"], second.GrantsAdded);
        Assertions.ViolatesRule("recertification.notes_required", () => Recertification.Record(agentId, RecertificationDecision.Retire, "reviewer", " ", [], first, now));
    }

    /// <summary>
    /// Returns an active application agent.
    /// </summary>
    /// <summary>
    /// class-limits and AU-01: promotion needs an active application-class successor and is recorded on both agents; an
    /// application agent is not promoted again.
    /// </summary>
    [Fact]
    public void Promotion_IsRecordedOnBothAgents()
    {
        var successor = Active();
        var enterprise = Agent.Register(
            "agent-low-code",
            successor.Definition(2) with { Class = AgentClass.Enterprise, CreatedVia = CreatedVia.LowCode, SensitiveDataCategories = [], Environments = [new AgentEnvironment(EnvironmentType.Prod, "spn-low-code")] },
            successor.Compliance,
            successor.Now);
        var draft = Agent.Register("agent-draft", successor.Definition() with { Environments = [new AgentEnvironment(EnvironmentType.Prod, "spn-draft")] }, successor.Compliance, successor.Now);

        Assertions.ViolatesRule("promotion.successor_not_ready", () => enterprise.PromoteTo(draft, successor.Now));
        Assertions.ViolatesRule("promotion.not_enterprise", () => successor.Agent.PromoteTo(draft, successor.Now));
        enterprise.PromoteTo(successor.Agent, successor.Now);

        Assert.Contains(enterprise.DomainEvents.OfType<AgentLifecycleEvent>(), e => e.Kind == AgentLifecycleKinds.Promoted && e.Detail.Contains(successor.Agent.ExternalKey, StringComparison.Ordinal));
        Assert.Contains(successor.Agent.DomainEvents.OfType<AgentLifecycleEvent>(), e => e.Kind == AgentLifecycleKinds.Promoted && e.Detail.Contains("agent-low-code", StringComparison.Ordinal));
    }

    private static AgentFixture Active()
    {
        var fixture = new AgentFixture(Hipaa).WithRequiredAgreement().WithApprovedAssessment().WithAttestation(TimeSpan.FromDays(800));
        fixture.Agent.TransitionTo(LifecycleState.Approved, fixture.Context(), null);
        fixture.Agent.TransitionTo(LifecycleState.Active, fixture.Context(), null);
        return fixture;
    }
}
