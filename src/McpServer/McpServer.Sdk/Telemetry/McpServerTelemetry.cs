using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace McpServer.Sdk.Telemetry;

/// <summary>
/// The connector's OpenTelemetry instruments (MS-I05, MS-O03, MS-N01). Tool spans continue the gateway's trace (W3C
/// <c>traceparent</c>) and carry the control-plane attributes: tool, data classes, sensitive-data flag, authorization
/// outcome and upstream time. The golden signals come from the meters: traffic and errors (<c>calls</c> by outcome
/// class), latency (<c>duration</c>, with upstream time measured separately), saturation (<c>active</c>). Nothing
/// records arguments or results.
/// </summary>
public static class McpServerTelemetry
{
    /// <summary>Activity source and meter name.</summary>
    public const string SourceName = "McpServer.Sdk";

    /// <summary>Tool spans.</summary>
    public static readonly ActivitySource Source = new(SourceName);

    /// <summary>Instruments.</summary>
    public static readonly Meter Meter = new(SourceName);

    /// <summary>Tool calls by tool, decision and outcome class.</summary>
    public static readonly Counter<long> Calls = Meter.CreateCounter<long>("mcp_server.tool.calls");

    /// <summary>Time inside the connector per call, in milliseconds (upstream time included).</summary>
    public static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("mcp_server.tool.duration", "ms");

    /// <summary>Time spent waiting for domain systems per call, in milliseconds (MS-N01 reports it separately).</summary>
    public static readonly Histogram<double> UpstreamDuration = Meter.CreateHistogram<double>("mcp_server.upstream.duration", "ms");

    /// <summary>Calls in progress (saturation).</summary>
    public static readonly UpDownCounter<long> Active = Meter.CreateUpDownCounter<long>("mcp_server.tool.active");

    /// <summary>Access-contract lookups by the tier that answered.</summary>
    public static readonly Counter<long> PolicyLookups = Meter.CreateCounter<long>("mcp_server.policy.lookups");

    /// <summary>Span attribute names.</summary>
    public static class Tags
    {
        /// <summary>Tool name (OpenTelemetry GenAI convention).</summary>
        public const string Tool = "gen_ai.tool.name";

        /// <summary>Operation (<c>execute_tool</c>).</summary>
        public const string Operation = "gen_ai.operation.name";

        /// <summary>MCP method.</summary>
        public const string Method = "mcp.method.name";

        /// <summary>Catalog key of the server.</summary>
        public const string ServerKey = "mcp_server.server.key";

        /// <summary>Server version.</summary>
        public const string ServerVersion = "mcp_server.server.version";

        /// <summary>Registry agent id.</summary>
        public const string AgentId = "mcp_server.agent.id";

        /// <summary>Persona of the person.</summary>
        public const string Persona = "mcp_server.persona";

        /// <summary>Pseudonym of the person (never the identifier).</summary>
        public const string SubjectPseudonym = "mcp_server.subject.pseudonym";

        /// <summary>Data classes the tool touches.</summary>
        public const string DataClasses = "mcp_server.data_classes";

        /// <summary>Whether the tool touches a sensitive (regulated) data category (the PHI-touch flag).</summary>
        public const string Sensitive = "mcp_server.sensitive";

        /// <summary>Authorization decision (<c>allow</c>, <c>deny</c>, <c>throttle</c>, <c>error</c>).</summary>
        public const string Decision = "mcp_server.decision";

        /// <summary>Refusal or failure reason.</summary>
        public const string Reason = "mcp_server.reason";

        /// <summary>Outcome class of the error contract.</summary>
        public const string OutcomeClass = "mcp_server.outcome.class";

        /// <summary>Time waiting for domain systems, in milliseconds.</summary>
        public const string UpstreamMs = "mcp_server.duration.upstream_ms";

        /// <summary>Properties removed by persona projection.</summary>
        public const string ProjectedFields = "mcp_server.projection.removed";

        /// <summary>Identifiers removed by de-identification (GR-07).</summary>
        public const string DeidentifiedFields = "mcp_server.deidentification.removed";

        /// <summary>Whether the caller could receive identifiers (GR-07).</summary>
        public const string Reidentified = "mcp_server.reidentified";

        /// <summary>Prompt name, for <c>prompts/get</c>.</summary>
        public const string Prompt = "mcp.prompt.name";

        /// <summary>Resource name (never its URI, which can carry identifiers), for <c>resources/read</c>.</summary>
        public const string Resource = "mcp_server.resource.name";
    }
}
