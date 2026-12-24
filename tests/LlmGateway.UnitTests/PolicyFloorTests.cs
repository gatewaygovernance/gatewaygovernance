using Gateway.TestSupport;
using LlmGateway.Pipeline.Controls;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Controls.Reporting;
using Platform.Policy.Client;

namespace LlmGateway.UnitTests;

/// <summary>
/// Policy floors bind the LLM gateway's allowlist and rate limits (ADR-0029), whichever id the registry sends.
/// </summary>
public sealed class PolicyFloorTests
{
    /// <summary>A floor under the current key or a former id keeps the control enforced; the strictest one wins.</summary>
    /// <param name="id">Id the registry sends.</param>
    /// <param name="control">Control it names.</param>
    [Theory]
    [InlineData("contract-authorization", LlmControls.ModelRouting)]
    [InlineData("MG-02", LlmControls.ModelRouting)]
    [InlineData("LG-06", LlmControls.ModelRouting)]
    [InlineData("MG-05", LlmControls.RateCeilings)]
    public void Floor_AppliesUnderEveryId(string id, string control)
    {
        var policy = TestPolicies.ClaimsAgent("spn-floor");
        var floors = new Dictionary<string, string> { [id] = "enforce" };

        Assert.Equal(ControlMode.Audit, new AuditControls().ModeFor(control, policy, DateTimeOffset.UtcNow));
        Assert.Equal(ControlMode.Enforce, new AuditControls().ModeFor(control, policy with { ControlFloors = floors }, DateTimeOffset.UtcNow));
        floors.TryAdd(control, "audit");
        Assert.Equal(ControlMode.Enforce, new AuditControls().ModeFor(control, policy with { ControlFloors = floors }, DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// A controls file that runs everything in audit mode.
    /// </summary>
    private sealed class AuditControls : IControls
    {
        /// <inheritdoc />
        public ControlMode ModeFor(string controlId, ControlTarget? target = null) => ControlMode.Audit;

        /// <inheritdoc />
        public bool AllowsPolicyOverrides(string controlId) => false;

        /// <inheritdoc />
        public T? SettingsFor<T>(string controlId) where T : class => null;

        /// <inheritdoc />
        public ControlsReport Report() => throw new NotSupportedException();
    }
}
