using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Gateway.Core;

/// <summary>
/// OpenTelemetry sources for the gateway (MG-I02): one span per pipeline stage, plus request and decision metrics.
/// </summary>
public static class GatewayTelemetry
{
    /// <summary>Activity source and meter name.</summary>
    public const string SourceName = "McpGateway";

    /// <summary>Activity source for gateway spans.</summary>
    public static readonly ActivitySource Source = new(SourceName);

    /// <summary>Meter for gateway metrics.</summary>
    public static readonly Meter Meter = new(SourceName);

    /// <summary>Gateway processing time per request, excluding nothing (backend time included).</summary>
    public static readonly Histogram<double> RequestDuration = Meter.CreateHistogram<double>("mcp_gateway.request.duration", "ms");

    /// <summary>Requests by method and outcome (allow / deny reason).</summary>
    public static readonly Counter<long> Decisions = Meter.CreateCounter<long>("mcp_gateway.decisions");

    /// <summary>Policy lookups by where they were answered (<c>l1</c>, <c>l2</c>, <c>registry</c>, <c>stale</c>).</summary>
    public static readonly Counter<long> PolicyLookups = Meter.CreateCounter<long>("mcp_gateway.policy.lookups");

    /// <summary>Inspected tool results by outcome.</summary>
    public static readonly Counter<long> InspectionOutcomes = Meter.CreateCounter<long>("mcp_gateway.inspection.outcomes");

    /// <summary>Manifest verifications by tool status (verified, mismatch, missing).</summary>
    public static readonly Counter<long> ManifestVerdicts = Meter.CreateCounter<long>("mcp_gateway.manifest.verdicts");

    /// <summary>Server circuits opened.</summary>
    public static readonly Counter<long> CircuitsOpened = Meter.CreateCounter<long>("mcp_gateway.backend.circuits_opened");

    /// <summary>Enforcement changes by level (EP-01 activations are <c>denied</c> and global <c>deny_all</c>).</summary>
    public static readonly Counter<long> EnforcementChanges = Meter.CreateCounter<long>("mcp_gateway.enforcement.changes");

    /// <summary>Tool calls by agent, server, tool and outcome class (OB-F06: per-agent tool failure rate).</summary>
    public static readonly Counter<long> ToolCalls = Meter.CreateCounter<long>("mcp_gateway.tool.calls");

    /// <summary>Calls whose result inspection blocked, by agent and server (OB-F06: per-agent guardrail block rate).</summary>
    public static readonly Counter<long> GuardrailBlocks = Meter.CreateCounter<long>("mcp_gateway.guardrail.blocks");

    /// <summary>
    /// Requests refused before the pipeline (foreign Origin, not acceptable, too large, unparseable, internal method), by
    /// reason. They carry no verified identity, so they are counted for alerting instead of written to the audit trail,
    /// which an unauthenticated caller could otherwise flood.
    /// </summary>
    public static readonly Counter<long> EarlyRefusals = Meter.CreateCounter<long>("mcp_gateway.requests.refused_early");

    /// <summary>Context item accumulating milliseconds spent in backend calls for the request.</summary>
    public const string UpstreamElapsedItem = "telemetry.upstream_ms";

    /// <summary>
    /// Adds time spent in a backend call to the request's upstream total.
    /// </summary>
    /// <param name="items">The request context's items.</param>
    /// <param name="elapsed">Time spent.</param>
    public static void AddUpstream(IDictionary<string, object?> items, TimeSpan elapsed) =>
        items[UpstreamElapsedItem] = (items.TryGetValue(UpstreamElapsedItem, out var value) && value is double ms ? ms : 0d) + elapsed.TotalMilliseconds;
}
