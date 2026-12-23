namespace McpServer.Sdk.Governance;

/// <summary>
/// What the platform must know about a prompt or a resource before it may be served (MS-F05, ADR-0010): the data
/// classes it delivers, the scope a caller needs, and its own rate limit. Prompts and resources are read-only context;
/// anything that changes state is a tool. Every governed prompt and resource carries one; one without it stops the
/// connector at startup.
/// </summary>
/// <param name="dataClasses">Data classes it delivers (at least one).</param>
/// <param name="requiredScope">Scope the caller's token must carry.</param>
/// <param name="callsPerMinute">Its own limit per agent.</param>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class ContextGovernanceAttribute(string[] dataClasses, string requiredScope, int callsPerMinute) : Attribute
{
    /// <summary>Data classes it delivers.</summary>
    public IReadOnlyList<string> DataClasses { get; } = dataClasses;

    /// <summary>Scope the caller's token must carry.</summary>
    public string RequiredScope { get; } = requiredScope;

    /// <summary>Requests per minute per agent.</summary>
    public int CallsPerMinute { get; } = callsPerMinute;
}
