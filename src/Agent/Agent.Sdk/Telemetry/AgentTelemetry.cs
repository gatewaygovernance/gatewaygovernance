using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Agent.Sdk.Telemetry;

/// <summary>
/// The agent's OpenTelemetry instruments (AR-I01): agent, model and tool spans in one trace that continues into both
/// gateways, with the OpenTelemetry GenAI attribute names and the prompt version on each. Spans never carry prompt,
/// answer or tool content.
/// </summary>
public static class AgentTelemetry
{
    /// <summary>Activity source and meter name.</summary>
    public const string SourceName = "Agent.Sdk";

    /// <summary>Spans.</summary>
    public static readonly ActivitySource Source = new(SourceName);

    /// <summary>Instruments.</summary>
    public static readonly Meter Meter = new(SourceName);

    /// <summary>Turns by status.</summary>
    public static readonly Counter<long> Turns = Meter.CreateCounter<long>("agent.turns");

    /// <summary>Turn duration in milliseconds.</summary>
    public static readonly Histogram<double> TurnDuration = Meter.CreateHistogram<double>("agent.turn.duration", "ms");

    /// <summary>Handoffs by trigger.</summary>
    public static readonly Counter<long> Handoffs = Meter.CreateCounter<long>("agent.handoffs");

    /// <summary>Span attribute names.</summary>
    public static class Tags
    {
        /// <summary>Operation: <c>invoke_agent</c>, <c>chat</c> or <c>execute_tool</c>.</summary>
        public const string Operation = "gen_ai.operation.name";

        /// <summary>Agent name.</summary>
        public const string AgentName = "gen_ai.agent.name";

        /// <summary>Requested model (catalog key).</summary>
        public const string Model = "gen_ai.request.model";

        /// <summary>Tool name.</summary>
        public const string Tool = "gen_ai.tool.name";

        /// <summary>Tokens a model call used.</summary>
        public const string Tokens = "gen_ai.usage.total_tokens";

        /// <summary>Prompt version (<c>name@version</c>).</summary>
        public const string PromptVersion = "agent.prompt.version";

        /// <summary>Conversation id: the session the control plane groups traces by (OB-F04).</summary>
        public const string ConversationId = "gen_ai.conversation.id";

        /// <summary>Persona of the person.</summary>
        public const string Persona = "agent.persona";

        /// <summary>Turn status.</summary>
        public const string Status = "agent.turn.status";

        /// <summary>Which bound stopped the turn (AR-F07).</summary>
        public const string StopReason = "agent.turn.stop_reason";

        /// <summary>Tool iterations used.</summary>
        public const string Iterations = "agent.turn.iterations";

        /// <summary>Gateway refusal reason.</summary>
        public const string RefusalReason = "agent.refusal.reason";

        /// <summary>Gateway refusal class.</summary>
        public const string RefusalClass = "agent.refusal.class";

        /// <summary>Handoff trigger: the reason code on the <c>handoff</c> span (OB-F14).</summary>
        public const string HandoffTrigger = "agent.handoff.trigger";

        /// <summary>Handoff id.</summary>
        public const string HandoffId = "agent.handoff.id";

        /// <summary>Staff member who acted on a handoff.</summary>
        public const string HandoffActor = "agent.handoff.actor";
    }
}
