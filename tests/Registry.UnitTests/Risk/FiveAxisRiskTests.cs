using Registry.Domain.Compliance;
using Registry.Domain.Contracts;
using Registry.Domain.Personas;
using Registry.Domain.Risk;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Risk;

/// <summary>
/// ADR-0012 slice 2: the persona and data axes are computed from what the agent can reach, the tier is the highest
/// axis, the proposer cannot lower a computed axis or confirm their own security axes, and a contract that widens
/// reach needs a covering assessment (GV-G11, GV-G12).
/// </summary>
public sealed class FiveAxisRiskTests
{
    private static readonly RiskDeclaration Read = new("read", "person", "internal");
    private readonly CatalogFixture _fixture = new();

    /// <summary>An internal persona with PHI scores persona 1 and data 4 (regulated); an external persona scores 3.</summary>
    [Fact]
    public void Axes_AreComputedFromReach()
    {
        var internalPhi = RiskAxisCalculator.Compute(_fixture.Terms().Grants, References(), [], Read, _fixture.Compliance);
        var external = RiskAxisCalculator.Compute(_fixture.Terms(persona: "member").Grants, References(), [], Read, _fixture.Compliance);
        var none = RiskAxisCalculator.Compute([], References(), [], new RiskDeclaration("write", "none", "partner"), _fixture.Compliance);

        Assert.Equal(new RiskAxisScores(1, 4, 1, 2, 1), internalPhi);
        Assert.Equal(4, internalPhi.Tier);
        Assert.Equal(3, external.Persona);
        Assert.Equal(new RiskAxisScores(1, 1, 3, 1, 3), none);
        Assert.Equal(4, RiskAxisCalculator.Compute([], References(), ["phi"], Read, _fixture.Compliance).Data);
        Assertions.ViolatesRule("risk.channel_unknown", () => RiskAxisCalculator.Compute([], References(), [], Read with { Channel = "tv" }, _fixture.Compliance));
    }

    /// <summary>Profiles compose axis scores to the highest per value, over the defaults.</summary>
    [Fact]
    public void ProfileAxes_ComposeStrictestWins()
    {
        var strict = Profiles.Load("hipaa") with { RiskAxes = new RiskAxisRules(Map(("internal", 2)), Map(), Map(), Map(), Map()) };
        var compliance = ComplianceComposer.Compose([strict]);

        Assert.Equal(2, compliance.RiskAxes.Persona["internal"]);
        Assert.Equal(3, compliance.RiskAxes.Persona["external"]);
    }

    /// <summary>A proposer may raise a computed axis but not lower it, and cannot confirm their own security axes.</summary>
    [Fact]
    public void Proposal_IsBoundedAndSeparated()
    {
        var computed = new RiskAxisScores(1, 4, 1, 2, 1);

        Assertions.ViolatesRule("risk.axis_below_computed", () => Assessment(computed, computed with { Data = 3 }));
        var raised = Assessment(computed, computed with { Persona = 2 });
        Assert.Equal(4, raised.Tier);
        Assertions.ViolatesRule("sod.self_confirmation", () => raised.ConfirmSecurityAxes("proposer", _fixture.Now));
        raised.ConfirmSecurityAxes("security", _fixture.Now);
        Assert.True(raised.Covers(computed));
    }

    /// <summary>
    /// A first contract is held to the declared scope (audit 2026-11, finding 3): an external persona above the agent's
    /// tier needs a covering assessment, as does adding a persona to an approved contract.
    /// </summary>
    [Fact]
    public void WideningContract_RequiresCoveringAssessment()
    {
        var previous = _fixture.Terms().Grants;
        var widened = previous.Append(new ContractGrant("member", CatalogFixture.ServerKey, CatalogFixture.PhiTool, ["claims"], 30)).ToList();
        var compliance = _fixture.Compliance;

        Assert.Empty(Retiering.Evaluate(null, previous, References(), [], 1, null, compliance));
        Assert.Contains("personas member above the declared tier 1", Assert.Single(Retiering.Evaluate(null, widened, References(), [], 1, null, compliance)).Message, StringComparison.Ordinal);
        Assert.Empty(Retiering.Evaluate(null, widened, References(), [], 3, null, compliance));
        Assert.Empty(Retiering.Evaluate(previous, previous, References(), [], 1, null, compliance));
        Assert.Equal("risk.retier_required", Assert.Single(Retiering.Evaluate(previous, widened, References(), [], 1, null, compliance)).Code);

        var computed = RiskAxisCalculator.Compute(widened, References(), [], Read, compliance);
        var assessment = Assessment(computed, computed);
        assessment.ConfirmSecurityAxes("security", _fixture.Now);
        Assert.Single(Retiering.Evaluate(previous, widened, References(), [], 1, assessment, compliance));

        foreach (var (approver, role) in new[] { ("a1", "Registry.Approver"), ("a2", "PrivacyOfficer"), ("a3", "SecurityOfficer") })
        {
            assessment.Approve(approver, role, null, _fixture.Now);
        }

        Assert.Empty(Retiering.Evaluate(previous, widened, References(), [], 1, assessment, compliance));
    }

    /// <summary>
    /// The fixture server and the personas.
    /// </summary>
    private GrantReferences References() => new(new Dictionary<string, Domain.Catalog.McpServer> { [CatalogFixture.ServerKey] = _fixture.Server() }, Personas());

    /// <summary>
    /// The HIPAA personas as seeded, plus <c>member</c> as external.
    /// </summary>
    private IReadOnlyDictionary<string, Persona> Personas()
    {
        var personas = CatalogFixture.Personas(_fixture.Compliance, _fixture.Now).ToDictionary();
        personas["member"] = Persona.Define(
            new PersonaDefinition("member", "Member", PersonaAudience.External, null, new AssuranceLevels(2, 2, 2), ["phi"], null, null, PersonaStatus.Live), _fixture.Compliance, _fixture.Now);
        return personas;
    }

    /// <summary>
    /// A five-axis assessment by <c>proposer</c>.
    /// </summary>
    private RiskAssessment Assessment(RiskAxisScores computed, RiskAxisScores proposed) =>
        RiskAssessment.FiveAxis(Guid.NewGuid(), "proposer", computed, proposed, Read, "assessed", null, _fixture.Now);

    /// <summary>
    /// A score map.
    /// </summary>
    private static Dictionary<string, int> Map(params (string Key, int Score)[] entries) => entries.ToDictionary(e => e.Key, e => e.Score);
}
