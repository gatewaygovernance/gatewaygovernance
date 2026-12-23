namespace Gateway.Transport;

/// <summary>
/// HTTP header names defined by the MCP streamable HTTP transport.
/// </summary>
public static class McpHeaders
{
    /// <summary>Session id assigned at initialization and echoed by the client on every later request (legacy revisions).</summary>
    public const string SessionId = "Mcp-Session-Id";

    /// <summary>Protocol revision of the request; on modern revisions it must equal the body's <c>_meta</c> version.</summary>
    public const string ProtocolVersion = "MCP-Protocol-Version";

    /// <summary>Mirror of the JSON-RPC <c>method</c> (modern revisions, every request).</summary>
    public const string Method = "Mcp-Method";

    /// <summary>Mirror of <c>params.name</c> or <c>params.uri</c> (modern revisions; <c>tools/call</c>, <c>resources/read</c>, <c>prompts/get</c>).</summary>
    public const string Name = "Mcp-Name";
}
