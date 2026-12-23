namespace McpServer.Sdk.Governance;

/// <summary>
/// What the platform must know about a tool before it may run (tool-metadata, MS-F03, MS-10): the data classes it reads and
/// writes, the scope a caller needs, whether it changes state, whether a retry is safe, and its own rate limit. Every
/// tool carries one; a tool without it stops the connector at startup. The manifest is generated from these values, so
/// the catalog and the code cannot disagree.
/// </summary>
/// <param name="dataClasses">Data classes the tool reads or returns (at least one).</param>
/// <param name="requiredScope">Scope the caller's token must carry.</param>
/// <param name="writes">Whether the tool changes state in a domain system.</param>
/// <param name="idempotent">Whether repeating the call with the same input has no further effect.</param>
/// <param name="callsPerMinute">The tool's own limit per agent.</param>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class ToolGovernanceAttribute(string[] dataClasses, string requiredScope, bool writes, bool idempotent, int callsPerMinute) : Attribute
{
    /// <summary>Data classes the tool reads or returns.</summary>
    public IReadOnlyList<string> DataClasses { get; } = dataClasses;

    /// <summary>Scope the caller's token must carry.</summary>
    public string RequiredScope { get; } = requiredScope;

    /// <summary>Whether the tool changes state.</summary>
    public bool Writes { get; } = writes;

    /// <summary>Whether a retry is safe.</summary>
    public bool Idempotent { get; } = idempotent;

    /// <summary>Calls per minute per agent.</summary>
    public int CallsPerMinute { get; } = callsPerMinute;

    /// <summary>Data classes the tool writes; defaults to <see cref="DataClasses"/> for a writing tool.</summary>
    public string[]? DataClassesWritten { get; set; }

    /// <summary>
    /// A valid input (JSON object) the contract verification exercises the tool with in non-production (MS-I06). The
    /// release gate fails a tool without one.
    /// </summary>
    public string? Example { get; set; }
}

/// <summary>
/// Minimum-necessary projection (MS-04): the property reaches only the listed personas, or every persona of the given
/// audience. Properties without it reach every persona the access contract grants the tool to. The connector applies
/// it before the result leaves it; it never relies on the gateway or the agent to strip fields.
/// </summary>
/// <param name="personas">Personas that may see the property.</param>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
public sealed class VisibleToAttribute(params string[] personas) : Attribute
{
    /// <summary>Personas that may see the property.</summary>
    public IReadOnlyList<string> Personas { get; } = personas;

    /// <summary>An audience (<c>internal</c> or <c>external</c>) whose personas may all see the property.</summary>
    public string? Audience { get; set; }
}
