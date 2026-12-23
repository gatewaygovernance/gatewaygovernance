using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace LlmGateway.Pipeline.Telemetry;

/// <summary>
/// OpenTelemetry sources for the LLM gateway (ADR-0017 decision 9, ADR-0014 conventions).
/// </summary>
public static class LlmTelemetry
{
    /// <summary>Activity source and meter name.</summary>
    public const string SourceName = "LlmGateway";

    /// <summary>Activity source for call spans.</summary>
    public static readonly ActivitySource Source = new(SourceName);

    /// <summary>Meter.</summary>
    public static readonly Meter Meter = new(SourceName);

    /// <summary>Calls by agent, model and outcome class.</summary>
    public static readonly Counter<long> Requests = Meter.CreateCounter<long>("llm_gateway.requests");

    /// <summary>Tokens by agent, model and type (<c>input</c>, <c>output</c>, <c>cached</c>).</summary>
    public static readonly Counter<long> Tokens = Meter.CreateCounter<long>("llm_gateway.tokens");

    /// <summary>Cost by agent, model and currency.</summary>
    public static readonly Counter<double> Cost = Meter.CreateCounter<double>("llm_gateway.cost");

    /// <summary>Guardrail blocks by agent, model and hook.</summary>
    public static readonly Counter<long> GuardrailBlocks = Meter.CreateCounter<long>("llm_gateway.guardrail.blocks");

    /// <summary>Budget utilization (0-1) by agent and budget, recorded after each settled call.</summary>
    public static readonly Histogram<double> BudgetUtilization = Meter.CreateHistogram<double>("llm_gateway.budget.utilization");

    /// <summary>Policy and allowlist lookups by the tier that answered.</summary>
    public static readonly Counter<long> PolicyLookups = Meter.CreateCounter<long>("llm_gateway.policy.lookups");

    /// <summary>Calls that fell back to another binding of the same model (provider fallback rate, OB-F06).</summary>
    public static readonly Counter<long> Fallbacks = Meter.CreateCounter<long>("llm_gateway.fallbacks");

    /// <summary>Call duration, provider time included.</summary>
    public static readonly Histogram<double> RequestDuration = Meter.CreateHistogram<double>("llm_gateway.request.duration", "ms");
}
