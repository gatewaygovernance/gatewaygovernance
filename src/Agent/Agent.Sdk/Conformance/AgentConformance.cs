using System.Reflection;

namespace Agent.Sdk.Conformance;

/// <summary>
/// The release gate's scan of an agent assembly. An agent fails it when it:
/// <list type="bullet">
/// <item>brings a model provider SDK, or a second agent framework (calls must go through the LLM gateway);</item>
/// <item>builds its own MCP or HTTP client to tools, or a domain-system client (tools must go through the MCP gateway);</item>
/// <item>embeds a vector store or database client (retrieval is an MCP tool, so projection applies);</item>
/// <item>acquires credentials itself (identity is an SDK primitive).</item>
/// </list>
/// </summary>
public static class AgentConformance
{
    private static readonly (string Prefix, string Rule)[] Forbidden =
    [
        ("OpenAI", "a model provider SDK; models are reached through the LLM gateway"),
        ("Azure.AI.OpenAI", "a model provider SDK; models are reached through the LLM gateway"),
        ("Azure.AI.Inference", "a model provider SDK; models are reached through the LLM gateway"),
        ("Anthropic", "a model provider SDK; models are reached through the LLM gateway"),
        ("Google.Cloud.AIPlatform", "a model provider SDK; models are reached through the LLM gateway"),
        ("Google.GenAI", "a model provider SDK; models are reached through the LLM gateway"),
        ("AWSSDK.BedrockRuntime", "a model provider SDK; models are reached through the LLM gateway"),
        ("Mistral", "a model provider SDK; models are reached through the LLM gateway"),
        ("OllamaSharp", "a model provider SDK; models are reached through the LLM gateway"),
        ("Microsoft.SemanticKernel", "a second agent framework needs a deviation ADR"),
        ("LangChain", "a second agent framework needs a deviation ADR"),
        ("AutoGen", "a second agent framework needs a deviation ADR"),
        ("ModelContextProtocol", "tools are reached through the SDK's MCP gateway client only"),
        ("Qdrant", "retrieval is an MCP tool, not an embedded vector store"),
        ("Pinecone", "retrieval is an MCP tool, not an embedded vector store"),
        ("Milvus", "retrieval is an MCP tool, not an embedded vector store"),
        ("Weaviate", "retrieval is an MCP tool, not an embedded vector store"),
        ("Azure.Search.Documents", "retrieval is an MCP tool, not an embedded vector store"),
        ("Npgsql", "state lives in the SDK's store; domain data comes through tools"),
        ("Microsoft.Data.SqlClient", "state lives in the SDK's store; domain data comes through tools"),
        ("Microsoft.EntityFrameworkCore", "state lives in the SDK's store; domain data comes through tools"),
        ("MongoDB.Driver", "state lives in the SDK's store; domain data comes through tools"),
        ("StackExchange.Redis", "state lives in the SDK's store; domain data comes through tools"),
        ("Azure.Identity", "the agent authenticates only through the SDK's workload identity"),
        ("Microsoft.Identity.Client", "the agent authenticates only through the SDK's workload identity"),
    ];

    /// <summary>
    /// Scans an agent.
    /// </summary>
    /// <param name="agent">The agent's assembly.</param>
    /// <returns>Violations; empty when the agent conforms.</returns>
    public static IReadOnlyList<string> Check(Assembly agent) => Check(agent.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty));

    /// <summary>
    /// Scans an agent's referenced assembly names.
    /// </summary>
    /// <param name="references">Referenced assembly names.</param>
    /// <returns>Violations; empty when the agent conforms.</returns>
    internal static IReadOnlyList<string> Check(IEnumerable<string> references) =>
    [
        .. references
            .SelectMany(reference => Forbidden.Where(f => reference.StartsWith(f.Prefix, StringComparison.Ordinal)).Select(f => $"{f.Rule} (references {reference})."))
            .Distinct(StringComparer.Ordinal),
    ];
}
