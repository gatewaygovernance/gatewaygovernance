using OpenTelemetry.Trace;

namespace Platform.Observability;

/// <summary>
/// Trace sampling for gateways (OB-O02, ADR-0014 decision 3). A trace is sampled by trace id at
/// <c>Telemetry:SampleRatio</c>, so every span of a trace shares the decision. An unsampled trace is still recorded
/// (<see cref="SamplingDecision.RecordOnly"/>), so the audit stage can mark a data-access, denied or failed call as
/// sampled before it ends. Lowering the ratio therefore never loses an audit-relevant call.
/// </summary>
/// <param name="ratio">Share of other calls to sample, 0-1.</param>
public sealed class GatewaySampler(double ratio) : Sampler
{
    private readonly TraceIdRatioBasedSampler _ratio = new(Math.Clamp(ratio, 0d, 1d));

    /// <inheritdoc />
    public override SamplingResult ShouldSample(in SamplingParameters samplingParameters)
    {
        if (samplingParameters.ParentContext.TraceFlags.HasFlag(System.Diagnostics.ActivityTraceFlags.Recorded))
        {
            return new SamplingResult(SamplingDecision.RecordAndSample);
        }

        return _ratio.ShouldSample(samplingParameters).Decision == SamplingDecision.RecordAndSample
            ? new SamplingResult(SamplingDecision.RecordAndSample)
            : new SamplingResult(SamplingDecision.RecordOnly);
    }
}
