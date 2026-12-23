namespace Observability.Core.Ingestion;

/// <summary>
/// The attributes the control plane reads or keeps. The gateways, the MCP server SDK and the agent SDK each use their
/// own namespace for the same fields, so each typed column lists every name it is read from.
/// </summary>
internal static class AttributeNames
{
    public static readonly string[] AgentId = ["mcp_gateway.agent.id", "llm_gateway.agent.id", "mcp_server.agent.id"];
    public static readonly string[] AgentKey = ["gen_ai.agent.name"];
    public static readonly string[] Environment = ["mcp_gateway.agent.environment", "llm_gateway.agent.environment"];
    public static readonly string[] Persona = ["mcp_gateway.persona", "llm_gateway.persona", "mcp_server.persona", "agent.persona"];
    public static readonly string[] Session = ["gen_ai.conversation.id", "mcp.session.id"];
    public static readonly string[] Subject = ["mcp_gateway.subject.pseudonym", "llm_gateway.subject.pseudonym", "mcp_server.subject.pseudonym"];
    public static readonly string[] Operation = ["gen_ai.operation.name"];
    public static readonly string[] Provider = ["gen_ai.provider.name"];
    public static readonly string[] Model = ["gen_ai.request.model"];
    public static readonly string[] ModelVersion = ["llm_gateway.model.version"];
    public static readonly string[] ResponseModel = ["gen_ai.response.model"];
    public static readonly string[] PromptVersion = ["llm_gateway.prompt.version", "agent.prompt.version"];
    public static readonly string[] Tool = ["gen_ai.tool.name"];
    public static readonly string[] Server = ["mcp_gateway.server.key", "mcp_server.server.key"];
    public static readonly string[] ServerVersion = ["mcp_gateway.server.version", "mcp_server.server.version"];
    public static readonly string[] InputTokens = ["gen_ai.usage.input_tokens"];
    public static readonly string[] OutputTokens = ["gen_ai.usage.output_tokens"];
    public static readonly string[] CachedTokens = ["gen_ai.usage.cache_read.input_tokens"];
    public static readonly string[] Cost = ["llm_gateway.cost"];
    public static readonly string[] Currency = ["llm_gateway.cost.currency"];
    public static readonly string[] FinishReason = ["gen_ai.response.finish_reasons"];
    public static readonly string[] Fallback = ["llm_gateway.fallback"];
    public static readonly string[] Ttft = ["llm_gateway.duration.ttft_ms"];
    public static readonly string[] Upstream = ["mcp_gateway.duration.upstream_ms", "llm_gateway.duration.upstream_ms", "mcp_server.duration.upstream_ms"];
    public static readonly string[] Gateway = ["mcp_gateway.duration.gateway_ms"];
    public static readonly string[] Decision = ["mcp_gateway.decision", "llm_gateway.decision", "mcp_server.decision"];
    public static readonly string[] Reason = ["mcp_gateway.reason", "llm_gateway.reason", "mcp_server.reason", "agent.refusal.reason"];
    public static readonly string[] OutcomeClass = ["mcp_gateway.outcome.class", "llm_gateway.outcome.class", "mcp_server.outcome.class", "agent.refusal.class"];
    public static readonly string[] Inspection = ["mcp_gateway.inspection.outcome", "llm_gateway.inspection.outcome"];
    public static readonly string[] HandoffTrigger = ["agent.handoff.trigger"];
    public static readonly string[] DataClasses = ["mcp_gateway.data_classes", "mcp_server.data_classes"];

    /// <summary>Prompt content (OpenTelemetry GenAI opt-in attributes).</summary>
    public static readonly string[] ContentInput = ["gen_ai.input.messages", "gen_ai.prompt"];

    /// <summary>Completion content.</summary>
    public static readonly string[] ContentOutput = ["gen_ai.output.messages", "gen_ai.completion"];

    /// <summary>Content never stored, whatever the policy: instructions and tool payloads.</summary>
    public static readonly HashSet<string> NeverStored = new(StringComparer.Ordinal)
    {
        "gen_ai.system_instructions", "gen_ai.tool.call.arguments", "gen_ai.tool.call.result", "gen_ai.tool.definitions",
    };

    /// <summary>Namespaces kept (ADR-0023 decision 2); anything else is dropped.</summary>
    public static readonly string[] AllowedPrefixes = ["gen_ai.", "mcp.", "mcp_gateway.", "llm_gateway.", "mcp_server.", "agent.", "jsonrpc."];

    /// <summary>Single attributes kept outside those namespaces.</summary>
    public static readonly HashSet<string> AllowedNames = new(StringComparer.Ordinal)
    {
        "error.type", "http.request.method", "http.response.status_code", "http.route", "server.address",
    };

    /// <summary>Longest attribute value kept.</summary>
    public const int MaxValueLength = 256;

    /// <summary>
    /// Name segments that mark an attribute as carrying content (prompts, messages, tool arguments or results), whatever
    /// its namespace: instrumentations name content differently (<c>gen_ai.prompt.0.content</c>), and none of it may
    /// reach the generic attribute store, which every reader sees. Content is kept only through the content policy.
    /// </summary>
    public static readonly HashSet<string> ContentSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "content", "contents", "message", "messages", "prompt", "prompts", "completion", "completions", "argument", "arguments",
        "result", "results", "text", "body", "instructions", "query", "input", "output", "choices", "transcript",
    };

    /// <summary>
    /// Whether an attribute name looks like it carries content.
    /// </summary>
    /// <param name="key">Attribute name.</param>
    /// <returns><c>true</c> when any segment is a content segment.</returns>
    public static bool LooksLikeContent(string key) =>
        key.Split('.', '_', '-', '[', ']').Any(ContentSegments.Contains);

    /// <summary>Every name read into a typed column, so it is not stored twice.</summary>
    public static readonly HashSet<string> Typed = new(
        new[]
        {
            AgentId, AgentKey, Environment, Persona, Session, Subject, Operation, Provider, Model, ModelVersion, ResponseModel, PromptVersion, Tool,
            Server, ServerVersion, InputTokens, OutputTokens, CachedTokens, Cost, Currency, FinishReason, Fallback, Ttft, Upstream, Gateway, Decision,
            Reason, OutcomeClass, Inspection, HandoffTrigger, DataClasses, ContentInput, ContentOutput,
        }.SelectMany(n => n),
        StringComparer.Ordinal);

    /// <summary>
    /// Whether an attribute may be stored.
    /// </summary>
    /// <param name="key">Attribute name.</param>
    /// <returns><c>true</c> when allowed.</returns>
    public static bool IsAllowed(string key) =>
        !NeverStored.Contains(key) && (AllowedNames.Contains(key) || AllowedPrefixes.Any(p => key.StartsWith(p, StringComparison.Ordinal)));
}
