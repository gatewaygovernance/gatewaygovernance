namespace Observability.Core.Packs;

/// <summary>
/// Drift thresholds for one agent (OB-F07). A signal is compared only when both windows have at least
/// <see cref="MinimumSamples"/> observations, so a quiet agent does not alert on noise.
/// </summary>
public sealed record DriftThresholds
{
    /// <summary>Largest allowed fall in the online evaluation pass rate.</summary>
    public double EvaluationDrop { get; init; } = 0.10;

    /// <summary>Largest allowed rise in the guardrail block rate.</summary>
    public double GuardrailBlockRise { get; init; } = 0.05;

    /// <summary>Largest allowed Jensen-Shannon divergence of tool usage.</summary>
    public double ToolDivergence { get; init; } = 0.20;

    /// <summary>Largest allowed relative change in mean output length.</summary>
    public double OutputLengthChange { get; init; } = 0.50;

    /// <summary>Largest allowed Jensen-Shannon divergence of finish and refusal reasons.</summary>
    public double FinishDivergence { get; init; } = 0.20;

    /// <summary>Whether a model or model version not seen in the baseline alerts.</summary>
    public bool AlertOnModelChange { get; init; } = true;

    /// <summary>Observations each window needs before a signal is compared.</summary>
    public int MinimumSamples { get; init; } = 20;

    /// <summary>
    /// Refuses thresholds that would disable a signal by being out of range.
    /// </summary>
    /// <returns>Problems; empty when valid.</returns>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        foreach (var (name, value) in new[] { ("evaluationDrop", EvaluationDrop), ("guardrailBlockRise", GuardrailBlockRise), ("toolDivergence", ToolDivergence), ("finishDivergence", FinishDivergence) })
        {
            if (value is <= 0 or >= 1) problems.Add($"{name} must be between 0 and 1.");
        }

        if (OutputLengthChange <= 0) problems.Add("outputLengthChange must be positive.");
        if (MinimumSamples is < 1 or > 10_000) problems.Add("minimumSamples must be between 1 and 10000.");
        return problems;
    }
}

/// <summary>
/// The standard dashboard and alert pack for one agent (OB-F09, OB-O01): its panels and the thresholds its alerts use.
/// Provisioned at onboarding, before the agent's first traffic.
/// </summary>
/// <param name="AgentId">Agent.</param>
/// <param name="Version">Pack version.</param>
/// <param name="Panels">Panels.</param>
/// <param name="Drift">Drift thresholds.</param>
/// <param name="BudgetCriticalShare">Share of the monthly budget spent at which the burn alert is critical.</param>
/// <param name="ProvisionedAt">When the pack was provisioned.</param>
/// <param name="ProvisionedBy">What provisioned it (<c>onboarding</c> or <c>backfill</c>).</param>
/// <param name="UpdatedAt">Last change.</param>
/// <param name="UpdatedBy">Who changed it last.</param>
public sealed record DashboardPack(
    Guid AgentId,
    int Version,
    IReadOnlyList<string> Panels,
    DriftThresholds Drift,
    double BudgetCriticalShare,
    DateTimeOffset ProvisionedAt,
    string ProvisionedBy,
    DateTimeOffset UpdatedAt,
    string UpdatedBy)
{
    /// <summary>Version of the standard pack.</summary>
    public const int StandardVersion = 1;

    /// <summary>Panels of the standard pack.</summary>
    public static readonly IReadOnlyList<string> StandardPanels = ["health", "ai_signals", "cost", "drift", "guardrails"];

    /// <summary>
    /// The standard pack for an agent.
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="provisionedBy">What provisioned it.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The pack.</returns>
    public static DashboardPack Standard(Guid agentId, string provisionedBy, DateTimeOffset now) =>
        new(agentId, StandardVersion, StandardPanels, new DriftThresholds(), 0.9, now, provisionedBy, now, provisionedBy);
}
