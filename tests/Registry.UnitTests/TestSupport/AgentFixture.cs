using Registry.Domain.Agents;
using Registry.Domain.Attestations;
using Registry.Domain.Compliance;
using Registry.Domain.Risk;
using Registry.Domain.Vendors;

namespace Registry.UnitTests.TestSupport;

/// <summary>
/// Builds a draft agent that touches one regulated category, plus the evidence (assessment, agreements, attestation)
/// needed to move it through its lifecycle. Each test removes one piece of evidence to check the matching guard.
/// </summary>
public sealed class AgentFixture
{
    /// <summary>Identity principal used for the agent's production environment.</summary>
    public const string Principal = "spn-claims-agent-prod";

    /// <summary>Risk tier used by default; high enough that every profile requires multiple approvals.</summary>
    public const int DefaultTier = 3;

    /// <summary>
    /// Creates the fixture for a scenario.
    /// </summary>
    /// <param name="scenarioKey">Regulatory scenario key (see <see cref="ProfileScenario.Keys"/>).</param>
    /// <param name="riskTier">Agent risk tier.</param>
    public AgentFixture(string scenarioKey, int riskTier = DefaultTier)
    {
        var scenario = ProfileScenario.Parse(scenarioKey);
        Scenario = scenario;
        Compliance = Profiles.Compose(scenario.ProfileIds);
        Vendor = new Vendor("Model Vendor Inc", Now);
        Agent = Agent.Register("claims-agent", Definition(riskTier), Compliance, Now);
    }

    /// <summary>The agent's sponsor, stable across <see cref="Definition"/> calls (the sponsor is fixed at registration).</summary>
    public Guid SponsorId { get; } = Guid.NewGuid();

    /// <summary>The agent's business theme.</summary>
    public Guid ThemeId { get; } = Guid.NewGuid();

    /// <summary>Fixed evaluation time.</summary>
    public DateTimeOffset Now { get; } = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);

    /// <summary>The scenario under test.</summary>
    public ProfileScenario Scenario { get; }

    /// <summary>Composed compliance rules.</summary>
    public ComplianceContext Compliance { get; }

    /// <summary>The agent's model vendor.</summary>
    public Vendor Vendor { get; }

    /// <summary>The agent under test.</summary>
    public Agent Agent { get; }

    /// <summary>The latest risk assessment, if any.</summary>
    public RiskAssessment? Assessment { get; private set; }

    /// <summary>Recorded attestations.</summary>
    public List<Attestation> Attestations { get; } = [];

    /// <summary>
    /// Builds a definition touching the scenario's category and using <see cref="Vendor"/>'s model.
    /// </summary>
    /// <param name="riskTier">Risk tier.</param>
    /// <returns>The definition.</returns>
    public AgentDefinition Definition(int riskTier = DefaultTier) => new(
        "Claims Agent",
        SponsorId,
        null,
        null,
        AgentClass.Application,
        riskTier,
        [Scenario.Category],
        ThemeId,
        CreatedVia.EngineeringPipeline,
        "abc123",
        [new AgentEnvironment(EnvironmentType.Prod, Principal)],
        [new ModelUsed(Vendor.Id, "model-x")],
        []);

    /// <summary>
    /// Gives the vendor an in-force agreement of the type the scenario's category requires.
    /// </summary>
    /// <returns>This fixture.</returns>
    public AgentFixture WithRequiredAgreement()
    {
        var today = DateOnly.FromDateTime(Now.UtcDateTime);
        Vendor.UpsertAgreement(
            new AgreementTerms(Scenario.RequiredAgreement, AgreementStatus.Active, today.AddYears(-1), today.AddYears(1), "contract-1"),
            Compliance,
            Now);
        return this;
    }

    /// <summary>
    /// Records an assessment at the agent's tier with exactly the approvals the active profiles require.
    /// </summary>
    /// <returns>This fixture.</returns>
    public AgentFixture WithApprovedAssessment()
    {
        Assessment = new RiskAssessment(Agent.Id, Agent.RiskTier, "assessor", "Assessed", null, Now);
        var requirement = Compliance.ApprovalRequirementFor(Agent.RiskTier);
        var roles = requirement.RequiredRoles.ToList();
        for (var i = 0; i < requirement.RequiredApprovals; i++)
        {
            Assessment.Approve($"approver-{i}", i < roles.Count ? roles[i] : "Registry.Approver", null, Now);
        }

        return this;
    }

    /// <summary>
    /// Records an assessment with no approvals.
    /// </summary>
    /// <returns>This fixture.</returns>
    public AgentFixture WithUnapprovedAssessment()
    {
        Assessment = new RiskAssessment(Agent.Id, Agent.RiskTier, "assessor", "Assessed", null, Now);
        return this;
    }

    /// <summary>
    /// Records an attestation of the agent's principal valid for the given duration.
    /// </summary>
    /// <param name="validFor">Validity period from <see cref="Now"/>.</param>
    /// <returns>This fixture.</returns>
    public AgentFixture WithAttestation(TimeSpan validFor)
    {
        Attestations.Add(Attestation.ForAgent(Agent, "workload-identity-federation", Principal, "attester", "evidence-1", Now + validFor, Now));
        return this;
    }

    /// <summary>
    /// Builds the guard context at the given time (defaults to <see cref="Now"/>).
    /// </summary>
    /// <param name="at">Evaluation time.</param>
    /// <returns>The guard context.</returns>
    public GuardContext Context(DateTimeOffset? at = null) =>
        new(Compliance, Assessment, Attestations, new Dictionary<Guid, Vendor> { [Vendor.Id] = Vendor }, at ?? Now);
}
