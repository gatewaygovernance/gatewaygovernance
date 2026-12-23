using Registry.Domain.Compliance;

namespace Registry.Domain.Risk;

/// <summary>
/// The tier an agent's controls follow: its declared tier, raised by any approved assessment at a higher tier (a
/// re-tier). Floors only ever raise controls, so the highest approved tier is the safe one, and an assessment that is
/// not approved never lowers it.
/// </summary>
public static class EffectiveRiskTier
{
    /// <summary>
    /// Returns the effective tier.
    /// </summary>
    /// <param name="declaredTier">The agent's declared tier.</param>
    /// <param name="assessments">The agent's assessments, approved or not.</param>
    /// <param name="compliance">Active compliance rules (approval requirements).</param>
    /// <returns>The highest of the declared tier and every approved assessment's tier.</returns>
    public static int For(int declaredTier, IEnumerable<RiskAssessment> assessments, ComplianceContext compliance) =>
        assessments.Where(a => a.IsApprovedUnder(compliance)).Select(a => a.Tier).Append(declaredTier).Max();
}
