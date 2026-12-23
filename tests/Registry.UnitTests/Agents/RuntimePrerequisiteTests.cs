using Registry.Domain.Agents;
using Registry.Domain.Contracts;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Agents;

/// <summary>
/// ADR-0016 slice 1: escalation routes are validated, evaluations are bounded, and content capture is refused over
/// regulated data.
/// </summary>
public sealed class RuntimePrerequisiteTests
{
    private readonly CatalogFixture _fixture = new();

    /// <summary>Routes are normalized; unknown or repeated severities and bad SLAs are refused.</summary>
    [Fact]
    public void EscalationRoutes_AreValidated()
    {
        var routes = EscalationRoute.Normalize([new("WARN", "claims-ops", "queue:claims", 60), new("critical", "sec-oncall", "pager:sec", 15)]);

        Assert.Equal(["critical", "warn"], routes.Select(r => r.Severity));
        Assertions.ViolatesRule("agent.escalation_severity_invalid", () => EscalationRoute.Normalize([new("urgent", "r", "c", 5)]));
        Assertions.ViolatesRule("agent.escalation_duplicate", () => EscalationRoute.Normalize([new("info", "a", "c", 5), new("info", "b", "c", 5)]));
        Assertions.ViolatesRule("validation.escalation.ackSlaMinutes_out_of_range", () => EscalationRoute.Normalize([new("info", "a", "c", 0)]));
    }

    /// <summary>Scores are 0-1 and evaluations are not dated in the future.</summary>
    [Fact]
    public void Evaluations_AreBounded()
    {
        var now = _fixture.Now;

        Assert.Equal(0.93, AgentEvaluation.Record(Guid.NewGuid(), "golden", 0.93, "claims-v3", "qa@example.test", now, null, "pipeline", now).Score);
        Assertions.ViolatesRule("evaluation.score_invalid", () => AgentEvaluation.Record(Guid.NewGuid(), "golden", 1.2, "d", "o", now, null, "p", now));
        Assertions.ViolatesRule("evaluation.in_future", () => AgentEvaluation.Record(Guid.NewGuid(), "golden", 0.5, "d", "o", now.AddDays(1), null, "p", now));
    }

    /// <summary>Content capture is refused for a capability over regulated data, and allowed otherwise.</summary>
    [Fact]
    public void ContentCapture_IsRefusedOverRegulatedData()
    {
        var server = _fixture.Server();
        var references = _fixture.References(server);
        var regulated = _fixture.Terms().Grants.Select(g => g with { CaptureContent = true }).ToList();

        Assertions.ViolatesRule("contract.capture_regulated", () => GrantValidator.Validate(regulated, _fixture.Compliance, references, _fixture.Now));
        Assert.All(GrantValidator.Validate(_fixture.Terms().Grants, _fixture.Compliance, references, _fixture.Now), g => Assert.False(g.CaptureContent));
    }
}
